using System.Collections.Concurrent;
using OpenDeploy.Client;
using OpenDeploy.Core.Packages;
using OpenDeploy.Engine;
using OpenDeploy.Protocol;

namespace OpenDeploy.Server;

/// <summary>
/// Runs deployments in the background, keeps their live state for the API while
/// they run, and saves each one to history when it finishes.
/// </summary>
public sealed partial class DeploymentManager(
    PackageRepository repository,
    DeploymentEngine engine,
    HistoryStore history,
    ILogger<DeploymentManager> log) : IDisposable
{
    private readonly ConcurrentDictionary<string, LiveDeployment> _live = new(StringComparer.OrdinalIgnoreCase);

    public int RunningCount => _live.Count;

    /// <summary>Raised when a deployment has finished and been saved to history.</summary>
    public event Action<DeploymentRecord>? Completed;

    public DeploymentStarted Start(string packageName, IReadOnlyList<string> targets, DeploymentOptions options) =>
        Start([packageName], null, false, targets, options);

    /// <summary>Starts deploying one or more packages, in order. Name labels the deployment (e.g. a group's name).</summary>
    public DeploymentStarted Start(IReadOnlyList<string> packageNames, string? name, bool continueAfterFailure, IReadOnlyList<string> targets, DeploymentOptions options)
    {
        if (targets.Count == 0)
        {
            throw new ArgumentException("No computers to deploy to.");
        }
        if (packageNames.Count == 0)
        {
            throw new ArgumentException("Choose at least one package.");
        }
        var packages = packageNames.Select(repository.Get).ToList();
        var validator = new PackageValidator(repository);
        foreach (var package in packages)
        {
            var problems = validator.Validate(package);
            if (problems.Count > 0)
            {
                throw new ArgumentException($"'{package.Name}' can't be deployed until these are fixed: {string.Join(" ", problems)}");
            }
        }

        var expanded = new PackageExpander(repository).ExpandMany(packages, name, continueAfterFailure);
        var id = DeploymentEngine.NewRunId();
        var live = new LiveDeployment(id, expanded.Package.Name, expanded.Package.Definition.Version, expanded.PackageNames, DateTimeOffset.Now, targets);
        _live[id] = live;
        Log.Started(log, id[..8], expanded.Package.Name, expanded.Package.Definition.Version, targets.Count);

        live.Task = Task.Run(async () =>
        {
            try
            {
                var record = await engine.DeployAsync(expanded, targets, options with { RunId = id }, new SyncProgress(live.Update), live.Cancellation.Token).ConfigureAwait(false);
                history.Save(record);
                Log.Finished(log, id[..8], record.Success, record.Failed, record.Offline);
                Completed?.Invoke(record);
            }
#pragma warning disable CA1031 // Log anything that escapes, rather than lose it on a background thread.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Log.Crashed(log, ex, id[..8]);
            }
            finally
            {
                _live.TryRemove(id, out _);
                live.Cancellation.Dispose();
            }
        });
        return new DeploymentStarted(id, targets.Count);
    }

    public bool Cancel(string id)
    {
        var live = FindLive(id);
        if (live is null)
        {
            return false;
        }
        Log.Cancelled(log, live.Id[..8]);
        live.Cancellation.Cancel();
        return true;
    }

    public IReadOnlyList<DeploymentSummary> List(int last)
    {
        var running = _live.Values.OrderByDescending(d => d.Started).Select(d => d.Summary()).ToList();
        var done = history.List(last).Where(r => !_live.ContainsKey(r.Id)).Select(Views.Summary);
        return [.. running.Concat(done).Take(Math.Max(last, running.Count))];
    }

    public DeploymentView? Get(string id)
    {
        var live = FindLive(id);
        if (live is not null)
        {
            return live.View();
        }
        var record = history.Find(id);
        return record is null ? null : Views.View(record);
    }

    /// <summary>Waits for a deployment to finish. For tests and shutdown.</summary>
    public async Task WaitAsync(string id, TimeSpan timeout)
    {
        if (FindLive(id)?.Task is { } task)
        {
            await task.WaitAsync(timeout).ConfigureAwait(false);
        }
    }

    public async Task StopAllAsync(TimeSpan timeout)
    {
        foreach (var d in _live.Values)
        {
            d.Cancellation.Cancel();
        }
        var tasks = _live.Values.Select(d => d.Task).OfType<Task>().ToArray();
        await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(timeout)).ConfigureAwait(false);
    }

    private LiveDeployment? FindLive(string id) =>
        _live.TryGetValue(id, out var d) ? d : _live.Values.FirstOrDefault(v => v.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase) && id.Length >= 4);

    public void Dispose()
    {
        foreach (var d in _live.Values)
        {
            d.Cancellation.Dispose();
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Deployment {Id} of {Package} {Version} to {Count} computer(s) started")]
        public static partial void Started(ILogger logger, string id, string package, string? version, int count);

        [LoggerMessage(Level = LogLevel.Information, Message = "Deployment {Id} finished: {Success} succeeded, {Failed} failed, {Offline} offline")]
        public static partial void Finished(ILogger logger, string id, int success, int failed, int offline);

        [LoggerMessage(Level = LogLevel.Error, Message = "Deployment {Id} failed")]
        public static partial void Crashed(ILogger logger, Exception ex, string id);

        [LoggerMessage(Level = LogLevel.Information, Message = "Deployment {Id} cancelled")]
        public static partial void Cancelled(ILogger logger, string id);
    }

    private sealed class SyncProgress(Action<TargetUpdate> action) : IProgress<TargetUpdate>
    {
        public void Report(TargetUpdate value) => action(value);
    }

    private sealed class LiveDeployment(string id, string package, string? version, IReadOnlyList<string> packages, DateTimeOffset started, IReadOnlyList<string> targets)
    {
        private readonly ConcurrentDictionary<string, TargetUpdate> _states =
            new(targets.Select(t => KeyValuePair.Create(t, new TargetUpdate(t, "Queued"))), StringComparer.OrdinalIgnoreCase);

        public string Id { get; } = id;
        public DateTimeOffset Started { get; } = started;
        public CancellationTokenSource Cancellation { get; } = new();
        public Task? Task { get; set; }

        public void Update(TargetUpdate u) => _states[u.Computer] = u;

        public DeploymentSummary Summary()
        {
            var states = _states.Values.ToList();
            int Count(string s) => states.Count(t => t.State == s);
            return new DeploymentSummary(Id, package, version, Started, null, DeploymentStates.Running, $"{Environment.UserDomainName}\\{Environment.UserName}",
                states.Count, states.Count(t => t.IsFinished), Count(RunStatus.Success), Count(RunStatus.Warning), Count(RunStatus.Skipped),
                states.Count(t => t.State is RunStatus.Failed or RunStatus.Cancelled), Count(RunStatus.Offline), packages);
        }

        public DeploymentView View() => new(Summary(), [.. _states.Values
            .OrderBy(t => t.Computer, StringComparer.OrdinalIgnoreCase)
            .Select(t => new TargetView(t.Computer, t.State, t.Detail, false, null, []))]);
    }
}

internal static class Views
{
    public static DeploymentSummary Summary(DeploymentRecord r) => new(
        r.Id, r.Package, r.PackageVersion, r.Started, r.Finished, DeploymentStates.Completed, r.RunBy,
        r.Targets, r.Targets, r.Success, r.Warning, r.Skipped, r.Failed, r.Offline, r.Packages.Count > 0 ? r.Packages : [r.Package]);

    public static DeploymentView View(DeploymentRecord r) => new(Summary(r), [.. r.Results.Select(t => new TargetView(
        t.Computer, t.Status, t.Message, t.RebootRequired, t.DurationSeconds,
        [.. t.Steps.Select(s => new StepView(s.Index, s.Name, s.Type, s.Status, s.ExitCode, s.Message, s.Output, s.DurationSeconds, s.Package))]))]);
}
