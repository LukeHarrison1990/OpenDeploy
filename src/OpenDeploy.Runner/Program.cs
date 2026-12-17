using OpenDeploy.Agent;
using OpenDeploy.Agent.Inventory;
using OpenDeploy.Protocol;
using OpenDeploy.Runner;

// ODRunner.exe is copied into a job folder (\\PC\ADMIN$\OpenDeploy\<run id>\) and
// started by the deploy engine as a temporary service running as SYSTEM.
// It runs the job in its own folder, then stops; the engine removes the service.
// If the folder holds scan.json instead of job.json, it scans the computer for the
// inventory and writes inventory.json.
//
//   ODRunner.exe             started by the Service Control Manager
//   ODRunner.exe run <dir>   run a job folder directly, for testing (as administrator)
//   ODRunner.exe scan <dir>  scan this computer into <dir>\inventory.json, for testing

if (args is ["scan", var scanDir])
{
    var folder = Path.GetFullPath(scanDir);
    Directory.CreateDirectory(folder);
    var report = await Scan(folder, CancellationToken.None).ConfigureAwait(false);
    Console.WriteLine($"Scanned {report.Computer} in {report.DurationSeconds:0.#}s: {report.Software.Count} programs, {report.Hotfixes.Count} updates. See {Path.Combine(folder, ScanFiles.Report)}");
    foreach (var e in report.Errors)
    {
        Console.Error.WriteLine("  " + e);
    }
    return 0;
}

if (args is ["run", var dir])
{
    var result = await RunJob(Path.GetFullPath(dir), CancellationToken.None).ConfigureAwait(false);
    Console.WriteLine($"Finished: {result}. See {Path.Combine(dir, JobFiles.Results)}");
    return result == RunStatus.Success ? 0 : 1;
}

var started = ServiceHost.TryRun(async ct =>
{
    if (File.Exists(Path.Combine(AppContext.BaseDirectory, ScanFiles.Request)))
    {
        await Scan(AppContext.BaseDirectory, ct).ConfigureAwait(false);
        return 0;
    }
    var status = await RunJob(AppContext.BaseDirectory, ct).ConfigureAwait(false);
    return status is RunStatus.Success or RunStatus.Skipped or RunStatus.RebootPending ? 0 : 1;
});
if (!started)
{
    Console.Error.WriteLine("ODRunner is started by OpenDeploy on target computers. To test a job folder: ODRunner.exe run <folder>");
    return 2;
}
return 0;

static async Task<string> RunJob(string jobDirectory, CancellationToken ct)
{
    var agent = new JobAgent(new WindowsTargetSystem(), new ProcessRunner());
    var result = await agent.RunAsync(jobDirectory, ct).ConfigureAwait(false);
    return result.Status;
}

static Task<InventoryReport> Scan(string directory, CancellationToken ct) =>
    new InventoryCollector(new WindowsInventorySource(new ProcessRunner())).RunAsync(directory, ct);
