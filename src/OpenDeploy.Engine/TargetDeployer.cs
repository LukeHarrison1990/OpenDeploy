using OpenDeploy.Core.Packages;
using OpenDeploy.Protocol;

namespace OpenDeploy.Engine;

/// <summary>
/// Deploys to one computer: copies the runner and package files to ADMIN$, runs the
/// runner as a temporary service, follows its progress, handles restarts, cleans up.
/// </summary>
internal sealed class TargetDeployer(
    IRemoteHost host,
    Job job,
    IReadOnlyList<FileSource> fileSources,
    RunnerFiles runners,
    DeploymentOptions options,
    int timeoutMinutes,
    EngineTimings timings,
    TimeProvider time,
    Action<TargetUpdate> report)
{
    private string Computer => host.ComputerName;
    private string ServiceName => "ODRunner_" + job.RunId[..8];
    private string JobDirectory => Path.Combine(host.AdminShare, "OpenDeploy", job.RunId);
    private string ImagePath => $"\"%SystemRoot%\\OpenDeploy\\{job.RunId}\\{JobFiles.Runner}\"";

    public async Task<TargetResult> RunAsync(CancellationToken ct)
    {
        var result = new TargetResult { Computer = Computer, StartTime = time.GetLocalNow() };
        var copied = false;
        try
        {
            Report("Connecting");
            if (!await host.IsReachableAsync(ct).ConfigureAwait(false))
            {
                result.Status = RunStatus.Offline;
                result.Message = "Not reachable on TCP 445 (file sharing). It may be off, or its firewall blocks File and Printer Sharing.";
                return result;
            }

            Report("Copying files");
            copied = true;
            CopyFiles();

            var startAt = 0;
            var reboots = 0;
            var packageErrors = new List<string>();
            while (true)
            {
                var pass = await RunPassAsync(startAt, ct).ConfigureAwait(false);
                result.Steps.AddRange(pass.Steps);
                result.RebootRequired |= pass.RebootRequired;

                // Packages that failed before a restart stay failed (and skipped) afterwards.
                job.FailedUnits = [.. pass.FailedUnits.Distinct()];
                packageErrors.AddRange(pass.PackageErrors);

                if (pass.Status == RunStatus.RebootPending && pass.NextStep is { } next)
                {
                    if (++reboots > options.MaxReboots)
                    {
                        throw new RemoteHostException($"The package restarted the computer more than {options.MaxReboots} time(s), so the deployment stopped.");
                    }
                    await WaitForRestartAsync(ct).ConfigureAwait(false);
                    startAt = next;
                    continue;
                }
                result.Status = pass.Status;
                // Every package that failed, before and after any restarts.
                result.Message = packageErrors.Count > 0 ? RunResult.Describe(packageErrors) : pass.Error;
                result.RebootRequired &= pass.Status != RunStatus.Skipped;
                return result;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            result.Status = RunStatus.Cancelled;
            result.Message = "Cancelled.";
            return result;
        }
#pragma warning disable CA1031 // One computer's failure, whatever it is, must not stop the others.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            result.Status = RunStatus.Failed;
            result.Message = ex is UnauthorizedAccessException
                ? $"Access to {host.AdminShare} was denied. The account running OpenDeploy needs to be a local administrator on {Computer}."
                : ex.Message;
            return result;
        }
        finally
        {
            if (copied && !options.KeepRemoteFiles && result.Status != RunStatus.Offline)
            {
                Report("Cleaning up");
                await CleanUpAsync().ConfigureAwait(false);
            }
            result.EndTime = time.GetLocalNow();
            result.DurationSeconds = Math.Round((result.EndTime - result.StartTime).TotalSeconds);
            report(new TargetUpdate(Computer, result.Status, result.Message));
        }
    }

    private void CopyFiles()
    {
        Directory.CreateDirectory(JobDirectory);
        var runner = host.Is64BitWindows() ? runners.X64 : runners.X86;
        File.Copy(runner, Path.Combine(JobDirectory, JobFiles.Runner), overwrite: true);
        for (var i = 0; i < fileSources.Count; i++)
        {
            var target = Path.Combine(JobDirectory, "files", i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(target);
            var source = fileSources[i];
            try
            {
                if (source.SingleFile)
                {
                    // A file that stays where it is (e.g. on \\server\share): the server reads it now.
                    File.Copy(source.Path, Path.Combine(target, Path.GetFileName(source.Path)), overwrite: true);
                }
                else if (Directory.Exists(source.Path))
                {
                    CopyDirectory(source.Path, target);
                }
                else if (PackageFilePaths.IsExternal(source.Path))
                {
                    throw new DirectoryNotFoundException($"The folder {source.Path} doesn't exist.");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && PackageFilePaths.IsExternal(source.Path))
            {
                throw new RemoteHostException(
                    $"Couldn't read {source.Path} to copy it to the computer: {ex.Message} The OpenDeploy Server reads it as its own account, so that account needs access.", ex);
            }
        }
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var dir in Directory.EnumerateDirectories(from))
        {
            CopyDirectory(dir, Path.Combine(to, Path.GetFileName(dir)));
        }
    }

    private async Task<RunResult> RunPassAsync(int startAt, CancellationToken ct)
    {
        job.StartAtStep = startAt;
        foreach (var f in new[] { JobFiles.Results, JobFiles.Progress })
        {
            File.Delete(Path.Combine(JobDirectory, f));
        }
        await File.WriteAllTextAsync(Path.Combine(JobDirectory, JobFiles.Job), ProtocolJson.Serialize(job), ct).ConfigureAwait(false);

        host.RemoveService(ServiceName);   // a leftover from an interrupted run
        host.CreateService(ServiceName, $"OpenDeploy runner {job.RunId[..8]}", ImagePath);
        try
        {
            host.StartService(ServiceName);
            Report("Running");
            var deadline = time.GetUtcNow().AddMinutes(timeoutMinutes);
            DateTimeOffset? stoppedSince = null;
            string? lastProgress = null;
            while (true)
            {
                await Task.Delay(timings.PollInterval, time, ct).ConfigureAwait(false);

                var results = ReadJson(JobFiles.Results, ProtocolJson.ReadResult);
                if (results is not null)
                {
                    return results;
                }
                var progress = ReadJson(JobFiles.Progress, ProtocolJson.ReadProgress);
                if (progress is not null)
                {
                    var text = $"Step {progress.Step}/{progress.Total}: {progress.Name}";
                    if (text != lastProgress)
                    {
                        Report("Running", text);
                        lastProgress = text;
                    }
                }
                if (host.QueryService(ServiceName) != RemoteServiceState.Running)
                {
                    stoppedSince ??= time.GetUtcNow();
                    if (time.GetUtcNow() - stoppedSince > timings.StoppedGrace)
                    {
                        throw new RemoteHostException("The runner stopped without reporting results. Run the deployment again with --keep-files and check agent.log in the job folder on the computer.");
                    }
                }
                if (time.GetUtcNow() > deadline)
                {
                    throw new TimeoutException($"The deployment didn't finish within {timeoutMinutes} minute(s).");
                }
            }
        }
        finally
        {
            try
            {
                host.RemoveService(ServiceName);
            }
            catch (RemoteHostException)
            {
                // Removed on the next attempt, or by the restart.
            }
        }
    }

    private T? ReadJson<T>(string name, Func<string, T?> parse) where T : class
    {
        var path = Path.Combine(JobDirectory, name);
        if (!File.Exists(path))
        {
            return null;
        }
        try
        {
            return parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
        {
            return null;   // mid-write; read it next time
        }
    }

    private async Task WaitForRestartAsync(CancellationToken ct)
    {
        Report("Waiting for restart");
        var downBy = time.GetUtcNow() + timings.GoDownTimeout;
        while (await host.IsReachableAsync(ct).ConfigureAwait(false))
        {
            if (time.GetUtcNow() > downBy)
            {
                throw new RemoteHostException($"The computer was asked to restart but didn't go offline within {timings.GoDownTimeout.TotalMinutes:0} minutes.");
            }
            await Task.Delay(timings.OfflinePollInterval, time, ct).ConfigureAwait(false);
        }
        Report("Restarting");
        var upBy = time.GetUtcNow().AddMinutes(options.RebootTimeoutMinutes);
        while (!await host.IsReachableAsync(ct).ConfigureAwait(false))
        {
            if (time.GetUtcNow() > upBy)
            {
                throw new RemoteHostException($"The computer didn't come back within {options.RebootTimeoutMinutes} minutes of restarting.");
            }
            await Task.Delay(timings.OfflinePollInterval, time, ct).ConfigureAwait(false);
        }
        Report("Back online");
        await Task.Delay(timings.SettleDelay, time, ct).ConfigureAwait(false);
    }

    private async Task CleanUpAsync()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(JobDirectory))
                {
                    Directory.Delete(JobDirectory, recursive: true);
                }
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(timings.PollInterval, time, CancellationToken.None).ConfigureAwait(false);   // the runner may still be exiting
            }
        }
    }

    private void Report(string state, string? detail = null) => report(new TargetUpdate(Computer, state, detail));
}
