using OpenDeploy.Agent;
using OpenDeploy.Protocol;
using OpenDeploy.Runner;

// ODRunner.exe is copied into a job folder (\\PC\ADMIN$\OpenDeploy\<run id>\) and
// started by the deploy engine as a temporary service running as SYSTEM.
// It runs the job in its own folder, then stops; the engine removes the service.
//
//   ODRunner.exe            started by the Service Control Manager
//   ODRunner.exe run <dir>  run a job folder directly, for testing (as administrator)

if (args is ["run", var dir])
{
    var result = await RunJob(Path.GetFullPath(dir), CancellationToken.None).ConfigureAwait(false);
    Console.WriteLine($"Finished: {result}. See {Path.Combine(dir, JobFiles.Results)}");
    return result == RunStatus.Success ? 0 : 1;
}

var started = ServiceHost.TryRun(async ct =>
{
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
