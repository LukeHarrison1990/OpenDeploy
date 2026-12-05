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

    Task<List<GroupView>> GetGroupsAsync(CancellationToken ct = default);

    Task<GroupView> SaveGroupAsync(GroupSave group, CancellationToken ct = default);

    Task DeleteGroupAsync(string name, CancellationToken ct = default);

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

    Task<List<ImportResult>> ImportAsync(ImportRequest request, CancellationToken ct = default);

    Task<List<UpdateView>> CheckUpdatesAsync(CancellationToken ct = default);

    Task<List<UpdateView>> UpdateAsync(IReadOnlyList<string> packageNames, CancellationToken ct = default);
}
