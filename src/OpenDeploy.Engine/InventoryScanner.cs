using OpenDeploy.Core.Inventory;
using OpenDeploy.Protocol;

namespace OpenDeploy.Engine;

/// <summary>How a scan of one computer went. Status is a <c>ScanStatuses</c> value; Report is set when it worked.</summary>
public sealed record ScanOutcome(string Computer, string Status, string? Message, InventoryReport? Report);

/// <summary>
/// Scans computers for the inventory the way deployments reach them: the runner is copied to
/// ADMIN$ with a scan.json, runs once as a temporary service (as SYSTEM), writes inventory.json,
/// and is removed. Nothing is installed or left behind, and only port 445 is needed.
/// </summary>
public sealed class InventoryScanner(
    Func<string, IRemoteHost> hostFactory,
    RunnerFiles runners,
    EngineTimings? timings = null,
    TimeProvider? time = null)
{
    private readonly EngineTimings _timings = timings ?? new EngineTimings();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Whether the computer answers on TCP 445 (file sharing), as deployments need.</summary>
    public async Task<bool> IsOnlineAsync(string computer, CancellationToken ct)
    {
        try
        {
            return await hostFactory(computer).IsReachableAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is RemoteHostException or System.Net.Sockets.SocketException or IOException)
        {
            return false;
        }
    }

    public async Task<ScanOutcome> ScanAsync(string computer, ScanRequest request, TimeSpan timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var host = hostFactory(computer);
        var id = DeploymentEngine.NewRunId();
        var folder = Path.Combine(host.AdminShare, "OpenDeploy", "scan-" + id);
        var service = "ODScan_" + id[..8];
        var copied = false;
        try
        {
            if (!await host.IsReachableAsync(ct).ConfigureAwait(false))
            {
                return new ScanOutcome(computer, ScanStatuses.Offline, "Not reachable on TCP 445 (file sharing). It may be off, or its firewall blocks File and Printer Sharing.", null);
            }

            Directory.CreateDirectory(folder);
            copied = true;
            File.Copy(host.Is64BitWindows() ? runners.X64 : runners.X86, Path.Combine(folder, JobFiles.Runner), overwrite: true);
            request.RunId = id;
            await File.WriteAllTextAsync(Path.Combine(folder, ScanFiles.Request), InventoryJson.Serialize(request), ct).ConfigureAwait(false);

            host.RemoveService(service);
            host.CreateService(service, $"OpenDeploy inventory scan {id[..8]}", $"\"%SystemRoot%\\OpenDeploy\\scan-{id}\\{JobFiles.Runner}\"");
            try
            {
                host.StartService(service);
                var deadline = _time.GetUtcNow() + timeout;
                DateTimeOffset? stoppedSince = null;
                var reportFile = Path.Combine(folder, ScanFiles.Report);
                while (true)
                {
                    await Task.Delay(_timings.PollInterval, _time, ct).ConfigureAwait(false);
                    if (File.Exists(reportFile) && TryRead(reportFile) is { } report)
                    {
                        report.Computer = computer;   // as people know it, rather than its NetBIOS name
                        return new ScanOutcome(computer, report.Errors.Count == 0 ? ScanStatuses.Success : ScanStatuses.Partial,
                            report.Errors.Count == 0 ? null : string.Join("\n", report.Errors), report);
                    }
                    if (host.QueryService(service) != RemoteServiceState.Running)
                    {
                        stoppedSince ??= _time.GetUtcNow();
                        if (_time.GetUtcNow() - stoppedSince > _timings.StoppedGrace)
                        {
                            return new ScanOutcome(computer, ScanStatuses.Failed, "The scanner stopped without reporting anything.", null);
                        }
                    }
                    if (_time.GetUtcNow() > deadline)
                    {
                        return new ScanOutcome(computer, ScanStatuses.Failed, $"The scan didn't finish within {timeout.TotalMinutes:0} minutes.", null);
                    }
                }
            }
            finally
            {
                try
                {
                    host.RemoveService(service);
                }
                catch (RemoteHostException)
                {
                    // Removed by the next scan's tidy-up, or a restart.
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            return new ScanOutcome(computer, ScanStatuses.Failed, $"Access to {host.AdminShare} was denied. The account running OpenDeploy needs to be a local administrator on {computer}.", null);
        }
#pragma warning disable CA1031 // One computer's failure, whatever it is, must not stop the others.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return new ScanOutcome(computer, ScanStatuses.Failed, ex.Message, null);
        }
        finally
        {
            if (copied)
            {
                await CleanUpAsync(folder).ConfigureAwait(false);
            }
        }
    }

    private static InventoryReport? TryRead(string file)
    {
        try
        {
            return InventoryJson.ReadReport(File.ReadAllText(file));
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
        {
            return null; // still being written
        }
    }

    private async Task CleanUpAsync(string folder)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(_timings.PollInterval, _time, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }
}
