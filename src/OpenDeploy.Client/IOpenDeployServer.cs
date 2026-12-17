namespace OpenDeploy.Client;

/// <summary>
/// What the OpenDeploy Server can do, as seen by the console and the command line.
/// <see cref="ServerClient"/> is the real implementation; tests use fakes.
/// </summary>
public interface IOpenDeployServer
{
    Task<ServerStatus> GetStatusAsync(CancellationToken ct = default);

    Task<List<PackageSummary>> GetPackagesAsync(CancellationToken ct = default);

    Task<PackageDetail> GetPackageAsync(string name, CancellationToken ct = default);

    Task<List<string>> ValidatePackageAsync(string name, CancellationToken ct = default);

    /// <summary>A package's package.yaml and files, for the editor.</summary>
    Task<PackageSource> GetPackageSourceAsync(string name, CancellationToken ct = default);

    /// <summary>Saves a new, changed or renamed package.</summary>
    Task<PackageSaved> SavePackageAsync(PackageSaveRequest request, CancellationToken ct = default);

    Task<PackageSaved> CopyPackageAsync(string name, string newName, CancellationToken ct = default);

    Task DeletePackageAsync(string name, CancellationToken ct = default);

    Task<PackageFileView> UploadPackageFileAsync(string name, string path, Stream content, CancellationToken ct = default);

    Task DeletePackageFileAsync(string name, string path, CancellationToken ct = default);

    Task<List<GroupView>> GetGroupsAsync(CancellationToken ct = default);

    Task<GroupView> SaveGroupAsync(GroupSave group, CancellationToken ct = default);

    Task DeleteGroupAsync(string name, CancellationToken ct = default);

    /// <summary>Moves packages and folders into a folder, or to the top level.</summary>
    Task MoveToFolderAsync(FolderMove move, CancellationToken ct = default);

    /// <summary>
    /// Changes made when folders replaced groups: packages that were in more than one group, and
    /// which folder each was kept in. Empty once acknowledged.
    /// </summary>
    Task<List<string>> GetFolderNotesAsync(CancellationToken ct = default);

    Task ClearFolderNotesAsync(CancellationToken ct = default);

    Task<List<string>> ResolveTargetsAsync(TargetQuery query, CancellationToken ct = default);

    /// <summary>What's inside a domain, OU or container; with no parent, the domain.</summary>
    Task<List<DirectoryItemView>> GetDirectoryChildrenAsync(string? parent, CancellationToken ct = default);

    Task<List<DirectoryItemView>> SearchDirectoryAsync(string text, CancellationToken ct = default);

    Task<List<string>> GetDirectoryComputersAsync(DirectoryComputersRequest request, CancellationToken ct = default);

    Task<DeploymentStarted> StartDeploymentAsync(DeploymentRequest request, CancellationToken ct = default);

    Task<List<DeploymentSummary>> GetDeploymentsAsync(int last = 50, CancellationToken ct = default);

    Task<DeploymentView> GetDeploymentAsync(string id, CancellationToken ct = default);

    Task CancelDeploymentAsync(string id, CancellationToken ct = default);

    Task<List<PopularView>> GetPopularAsync(CancellationToken ct = default);

    /// <summary>Searches every package in WinGet (the server keeps a copy of WinGet's index).</summary>
    Task<LibrarySearchResult> SearchLibraryAsync(string text, int max = 200, CancellationToken ct = default);

    /// <summary>A WinGet package's details, and which installer importing it would use.</summary>
    Task<LibraryDetailsView> GetLibraryDetailsAsync(string id, string architecture, string preferType, CancellationToken ct = default);

    Task<List<ImportResult>> ImportAsync(ImportRequest request, CancellationToken ct = default);

    /// <summary>Reads PDQ Deploy exports and says what importing them would do.</summary>
    Task<ImportPreview> PreviewPdqImportAsync(PdqImportRequest request, CancellationToken ct = default);

    Task<ImportSummary> ImportPdqAsync(PdqImportRequest request, CancellationToken ct = default);

    /// <summary>Writes an OpenDeploy export (.odpack) to <paramref name="destination"/>. Returns notes about anything left out.</summary>
    Task<List<string>> ExportAsync(ExportRequest request, Stream destination, CancellationToken ct = default);

    /// <summary>Sends an OpenDeploy export to the server and says what importing it would do.</summary>
    Task<ArchiveUploaded> UploadImportAsync(Stream archive, CancellationToken ct = default);

    Task<ImportSummary> ImportArchiveAsync(ArchiveImportRequest request, CancellationToken ct = default);

    Task<List<UpdateView>> CheckUpdatesAsync(CancellationToken ct = default);

    Task<List<UpdateView>> UpdateAsync(IReadOnlyList<string> packageNames, CancellationToken ct = default);

    // ---- Inventory ----

    Task<InventoryStatus> GetInventoryStatusAsync(CancellationToken ct = default);

    /// <summary>Computers in the inventory; with a collection (ID or name), just the ones in it.</summary>
    Task<List<ComputerView>> GetComputersAsync(string? collection = null, CancellationToken ct = default);

    Task<ComputerDetailView> GetComputerAsync(string name, CancellationToken ct = default);

    Task<AddComputersResult> AddComputersAsync(AddComputersRequest request, CancellationToken ct = default);

    Task RemoveComputersAsync(IReadOnlyList<string> computers, CancellationToken ct = default);

    Task SetComputerNotesAsync(string name, string? notes, CancellationToken ct = default);

    Task<ScanQueued> ScanAsync(IReadOnlyList<string> computers, CancellationToken ct = default);

    Task<WakeResult> WakeAsync(IReadOnlyList<string> computers, CancellationToken ct = default);

    Task<List<CollectionView>> GetCollectionsAsync(CancellationToken ct = default);

    Task<List<string>> GetCollectionMembersAsync(string collection, CancellationToken ct = default);

    Task<CollectionPreview> PreviewCollectionAsync(Protocol.CollectionDefinition collection, CancellationToken ct = default);

    /// <summary>Saves a new (no ID) or changed collection.</summary>
    Task<CollectionView> SaveCollectionAsync(Protocol.CollectionDefinition collection, CancellationToken ct = default);

    Task DeleteCollectionAsync(string id, CancellationToken ct = default);

    Task<List<FieldView>> GetInventoryFieldsAsync(CancellationToken ct = default);

    Task<List<SoftwareView>> GetSoftwareAsync(string? search = null, CancellationToken ct = default);

    Task<List<SoftwareInstallView>> GetSoftwareInstallsAsync(string name, string? version = null, CancellationToken ct = default);

    /// <summary>Changes over the last few days, for one computer or all.</summary>
    Task<List<ChangeView>> GetChangesAsync(string? computer = null, int days = 30, CancellationToken ct = default);

    Task<Protocol.InventorySettings> GetInventorySettingsAsync(CancellationToken ct = default);

    Task<Protocol.InventorySettings> SaveInventorySettingsAsync(Protocol.InventorySettings settings, CancellationToken ct = default);

    Task<SyncResult> SyncActiveDirectoryAsync(CancellationToken ct = default);

    /// <summary>Packages that would update computers with older versions of their programs, most computers first.</summary>
    Task<List<UpdateNeededView>> GetUpdatesNeededAsync(CancellationToken ct = default);
}
