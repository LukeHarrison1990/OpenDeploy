using OpenDeploy.Core.Packages;
using OpenDeploy.Protocol;

namespace OpenDeploy.Engine;

/// <summary>Deploys a package to many computers at once, a few at a time.</summary>
public sealed class DeploymentEngine(
    Func<string, IRemoteHost> hostFactory,
    RunnerFiles runners,
    EngineTimings? timings = null,
    TimeProvider? time = null)
{
    /// <summary>A new deployment ID: 32 hex characters; the first 8 are shown to people.</summary>
    public static string NewRunId() => Guid.NewGuid().ToString("N");

    private readonly EngineTimings _timings = timings ?? new EngineTimings();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<DeploymentRecord> DeployAsync(
        ExpandedPackage package,
        IReadOnlyCollection<string> targets,
        DeploymentOptions options,
        IProgress<TargetUpdate>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(options.ThrottleLimit, 1);
        var runId = options.RunId ?? NewRunId();
        var started = _time.GetLocalNow();
        var timeout = options.TimeoutMinutes > 0 ? options.TimeoutMinutes : package.Package.Definition.Options.TimeoutMinutes ?? 120;
        var sync = new object();
        void Report(TargetUpdate u)
        {
            lock (sync)
            {
                progress?.Report(u);
            }
        }

        using var gate = new SemaphoreSlim(options.ThrottleLimit);
        var tasks = targets.Select(async computer =>
        {
            Report(new TargetUpdate(computer, "Queued"));
            await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (ct.IsCancellationRequested)
                {
                    var now = _time.GetLocalNow();
                    Report(new TargetUpdate(computer, RunStatus.Cancelled));
                    return new TargetResult { Computer = computer, Status = RunStatus.Cancelled, Message = "Cancelled before it started.", StartTime = now, EndTime = now };
                }
                // Each computer gets its own copy of the job, because restarts change where it starts.
                var job = JobBuilder.Build(package, runId);
                var deployer = new TargetDeployer(hostFactory(computer), job, package.FileSources, runners, options, timeout, _timings, _time, Report);
                return await deployer.RunAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        return new DeploymentRecord
        {
            Id = runId,
            Package = package.Package.Name,
            Packages = [.. package.PackageNames],
            PackageVersion = package.Package.Definition.Version,
            Started = started,
            Finished = _time.GetLocalNow(),
            RunBy = $"{Environment.UserDomainName}\\{Environment.UserName}",
            Console = Environment.MachineName,
            Targets = results.Length,
            Success = results.Count(r => r.Status == RunStatus.Success),
            Warning = results.Count(r => r.Status == RunStatus.Warning),
            Skipped = results.Count(r => r.Status == RunStatus.Skipped),
            Failed = results.Count(r => r.Status is RunStatus.Failed or RunStatus.Cancelled),
            Offline = results.Count(r => r.Status == RunStatus.Offline),
            Results = [.. results.OrderBy(r => r.Computer, StringComparer.OrdinalIgnoreCase)],
        };
    }
}
