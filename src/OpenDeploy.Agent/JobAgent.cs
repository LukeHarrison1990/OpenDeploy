using System.Diagnostics;
using System.Text;
using OpenDeploy.Protocol;

namespace OpenDeploy.Agent;

/// <summary>
/// Runs a job folder: reads job.json, checks the package conditions, runs each
/// step whose conditions pass, and writes progress.json, agent.log and finally
/// results.json. Mirrors the PowerShell prototype's ODAgent.ps1.
/// </summary>
public sealed class JobAgent(ITargetSystem system, IProcessRunner processes, TimeProvider? time = null)
{
    private const int MaxOutput = 4000;
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConditionEvaluator _conditions = new(system, processes);

    public async Task<RunResult> RunAsync(string jobDirectory, CancellationToken ct = default)
    {
        var log = new JobLog(Path.Combine(jobDirectory, JobFiles.Log), _time);
        var result = new RunResult { Computer = Environment.MachineName, StartTime = _time.GetLocalNow() };
        try
        {
            log.Write($"Agent started on {Environment.MachineName}");
            var job = ProtocolJson.ReadJob(await File.ReadAllTextAsync(Path.Combine(jobDirectory, JobFiles.Job), ct).ConfigureAwait(false));
            log.Write($"Package '{job.PackageName}' {job.PackageVersion}, {job.Steps.Count} step(s), starting at step {job.StartAtStep + 1}");

            if (job.StartAtStep == 0)
            {
                var pc = await _conditions.EvaluateAllAsync(job.Conditions, ct).ConfigureAwait(false);
                if (!pc.Passed)
                {
                    result.Status = RunStatus.Skipped;
                    result.Error = $"Package conditions not met: {pc.Detail}";
                    log.Write(result.Error);
                    return result;
                }
            }

            var anyFailed = false;
            result.FailedUnits.AddRange(job.FailedUnits);
            for (var i = job.StartAtStep; i < job.Steps.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var step = job.Steps[i];
                log.Write($"Step {i + 1}/{job.Steps.Count}: {step.Name} [{step.Type}]");
                // Only for the console's "Step 2/5" text: never worth failing the deployment over.
                TryWriteAtomic(Path.Combine(jobDirectory, JobFiles.Progress), ProtocolJson.Serialize(new RunProgress { Step = i + 1, Total = job.Steps.Count, Name = step.Name }));

                var sr = new StepResult { Index = i, Name = step.Name, Package = step.Package, Type = step.Type, StartTime = _time.GetLocalNow() };
                result.Steps.Add(sr);
                var sw = Stopwatch.StartNew();

                if (result.FailedUnits.Contains(step.Unit))
                {
                    sr.Status = StepStatus.Skipped;
                    sr.Message = "Skipped because an earlier step of this package failed";
                    log.Write("  skipped: an earlier step of this package failed");
                    continue;
                }

                var cr = await _conditions.EvaluateAllAsync(step.Conditions, ct).ConfigureAwait(false);
                if (!cr.Passed)
                {
                    sr.Status = StepStatus.Skipped;
                    sr.Message = cr.Detail;
                    log.Write($"  skipped: {cr.Detail}");
                    continue;
                }

                if (step.Type == "Reboot")
                {
                    sr.Status = StepStatus.Success;
                    sr.Message = "Restarting the computer";
                    if (i < job.Steps.Count - 1)
                    {
                        result.Status = RunStatus.RebootPending;
                        result.NextStep = i + 1;
                    }
                    var delay = step.DelaySeconds ?? 15;
                    log.Write($"  restarting in {delay} seconds");
                    system.Restart(delay, "OpenDeploy: restarting to continue a software deployment");
                    break;
                }

                var timeout = TimeSpan.FromMinutes(step.TimeoutMinutes ?? job.StepTimeoutMinutes);
                try
                {
                    var r = await RunStepAsync(step, jobDirectory, timeout, log, ct).ConfigureAwait(false);
                    sr.ExitCode = r.ExitCode;
                    sr.Output = Tail(r.Output);
                    if (r.TimedOut)
                    {
                        sr.Status = StepStatus.Failed;
                        sr.Message = $"Timed out after {timeout.TotalMinutes:0} minute(s)";
                    }
                    else if (step.SuccessCodes.Contains(r.ExitCode))
                    {
                        sr.Status = StepStatus.Success;
                        if (r.ExitCode is 3010 or 1641)
                        {
                            result.RebootRequired = true;
                            sr.Message = "Succeeded; a restart is needed to finish";
                        }
                    }
                    else
                    {
                        sr.Status = StepStatus.Failed;
                        sr.Message = $"Exit code {r.ExitCode} isn't a success code ({string.Join(", ", step.SuccessCodes)})";
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    sr.Status = StepStatus.Failed;
                    sr.Message = ex.Message;
                }
                sr.DurationSeconds = Math.Round(sw.Elapsed.TotalSeconds, 1);
                log.Write($"  {sr.Status}{(sr.ExitCode is null ? string.Empty : $" (exit {sr.ExitCode})")}{(sr.Message is null ? string.Empty : ": " + sr.Message)}");

                if (sr.Status == StepStatus.Failed)
                {
                    anyFailed = true;
                    if (!step.ContinueOnError)
                    {
                        var error = $"Step {i + 1} '{step.Name}'{(step.Package is null ? string.Empty : $" of {step.Package}")} failed: {sr.Message}";
                        if (job.ContinueAfterFailure)
                        {
                            // Skip the rest of this package; carry on with the next one.
                            result.FailedUnits.Add(step.Unit);
                            result.PackageErrors.Add(error);
                            log.Write("  carrying on with the next package");
                            continue;
                        }
                        result.Status = RunStatus.Failed;
                        result.Error = error;
                        break;
                    }
                }
            }

            if (result.Status == RunStatus.Running)
            {
                result.Status = result.FailedUnits.Count > 0 ? RunStatus.Failed
                    : anyFailed ? RunStatus.Warning
                    : RunStatus.Success;
                if (result.FailedUnits.Count > 0)
                {
                    result.Error = result.PackageErrors.Count > 0
                        ? RunResult.Describe(result.PackageErrors)
                        : "A package failed before the computer restarted.";
                }
            }
            return result;
        }
        catch (OperationCanceledException)
        {
            result.Status = RunStatus.Cancelled;
            result.Error = "The deployment was cancelled.";
            return result;
        }
        catch (Exception ex)
        {
            result.Status = RunStatus.Failed;
            result.Error = $"Agent error: {ex.Message}";
            return result;
        }
        finally
        {
            result.EndTime = _time.GetLocalNow();
            log.Write($"Finished: {result.Status}");
            WriteAtomic(Path.Combine(jobDirectory, JobFiles.Results), ProtocolJson.Serialize(result));
        }
    }

    private async Task<ProcessResult> RunStepAsync(JobStep step, string jobDirectory, TimeSpan timeout, JobLog log, CancellationToken ct)
    {
        var filesRoot = Path.Combine(jobDirectory, step.FilesRoot.Replace('\\', Path.DirectorySeparatorChar));
        var windows = system.WindowsDirectory;
        switch (step.Type)
        {
            case "Install":
            {
                var file = Path.Combine(filesRoot, (step.File ?? string.Empty).Replace('\\', Path.DirectorySeparatorChar));
                if (!File.Exists(file))
                {
                    throw new FileNotFoundException($"The installer '{step.File}' isn't in the package files on this computer.");
                }
                var logFile = Path.Combine(jobDirectory, $"msi-step{step.Index + 1}.log");
                var cmd = StepCommands.Install(windows, file, step.Parameters, logFile);
                var r = await Run(cmd, filesRoot).ConfigureAwait(false);
                if (r.ExitCode != 0 && File.Exists(logFile))
                {
                    var tail = File.ReadLines(logFile, Encoding.Unicode).TakeLast(40);
                    r = r with { Output = r.Output + "\n--- Windows Installer log (last 40 lines) ---\n" + string.Join('\n', tail) };
                }
                return r;
            }
            case "Command":
            {
                var script = Path.Combine(jobDirectory, $"step{step.Index + 1}.cmd");
                await File.WriteAllTextAsync(script, $"@echo off\r\ncd /d \"{filesRoot}\"\r\n{step.Command}\r\n", ct).ConfigureAwait(false);
                return await Run(new(Path.Combine(windows, "System32", "cmd.exe"), $"/c \"{script}\""), filesRoot).ConfigureAwait(false);
            }
            case "PowerShell":
            {
                var script = Path.Combine(jobDirectory, $"step{step.Index + 1}.ps1");
                var body = $"Set-Location -LiteralPath '{filesRoot.Replace("'", "''", StringComparison.Ordinal)}'\r\n{step.Script}\r\n";
                await File.WriteAllTextAsync(script, body, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct).ConfigureAwait(false);
                return await Run(new(StepCommands.PowerShellPath(windows), $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\""), filesRoot).ConfigureAwait(false);
            }
            case "FileCopy":
                return CopyFiles(filesRoot, step);
            case "Uninstall":
                return await UninstallAsync(step, filesRoot, timeout, log, ct).ConfigureAwait(false);
            case "Sleep":
            {
                var seconds = step.Seconds ?? 10;
                await Task.Delay(TimeSpan.FromSeconds(seconds), _time, ct).ConfigureAwait(false);
                return new ProcessResult(0, $"Waited {seconds} seconds", false);
            }
            case "Message":
            {
                var msg = Path.Combine(windows, "System32", "msg.exe");
                if (!system.FileExists(msg))
                {
                    return new ProcessResult(0, "msg.exe isn't available on this edition of Windows, so the message wasn't shown.", false);
                }
                var text = (step.Text ?? string.Empty).Replace('"', '\'');
                var r = await Run(new(msg, $"* /TIME:{step.Seconds ?? 60} \"{text}\""), filesRoot).ConfigureAwait(false);
                return r with { ExitCode = 0 };   // msg.exe fails harmlessly when nobody is logged on
            }
            default:
                throw new InvalidOperationException($"Unknown step type '{step.Type}'.");
        }

        Task<ProcessResult> Run(CommandLine cmd, string workingDirectory)
        {
            log.Write($"  run: \"{cmd.FileName}\" {cmd.Arguments}");
            return processes.RunAsync(cmd.FileName, cmd.Arguments, workingDirectory, timeout, ct);
        }
    }

    private ProcessResult CopyFiles(string filesRoot, JobStep step)
    {
        var destination = system.ExpandEnvironment(step.Destination ?? string.Empty);
        Directory.CreateDirectory(destination);
        var source = (step.Source ?? string.Empty).Replace('\\', Path.DirectorySeparatorChar);
        var dir = Path.GetDirectoryName(source) ?? string.Empty;
        var pattern = Path.GetFileName(source);
        var searchDir = Path.Combine(filesRoot, dir);
        if (pattern.Length == 0)
        {
            pattern = "*";
        }
        var copied = 0;
        if (Directory.Exists(searchDir))
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(searchDir, pattern))
            {
                var target = Path.Combine(destination, Path.GetFileName(path));
                if (Directory.Exists(path))
                {
                    CopyDirectory(path, target);
                }
                else
                {
                    File.Copy(path, target, overwrite: true);
                }
                copied++;
            }
        }
        if (copied == 0)
        {
            throw new FileNotFoundException($"Nothing in the package files matches '{step.Source}'.");
        }
        return new ProcessResult(0, $"Copied {copied} item(s) to {destination}", false);
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var sub in Directory.EnumerateDirectories(from))
        {
            CopyDirectory(sub, Path.Combine(to, Path.GetFileName(sub)));
        }
    }

    private async Task<ProcessResult> UninstallAsync(JobStep step, string filesRoot, TimeSpan timeout, JobLog log, CancellationToken ct)
    {
        var apps = system.GetInstalledApps().Where(a => step.Application.Any(p => WildcardText.IsMatch(a.DisplayName, p))).ToList();
        if (apps.Count == 0)
        {
            return new ProcessResult(0, $"Nothing installed matches {string.Join(" / ", step.Application)}; nothing to do.", false);
        }
        var output = new StringBuilder();
        long exit = 0;
        foreach (var app in apps)
        {
            output.Append("Uninstalling ").Append(app.DisplayName).Append(' ').AppendLine(app.DisplayVersion);
            var cmd = StepCommands.Uninstall(system.WindowsDirectory, app, step.Parameters);
            if (cmd is null)
            {
                output.AppendLine("  It doesn't register an uninstall command, so it was left alone.");
                continue;
            }
            log.Write($"  run: \"{cmd.FileName}\" {cmd.Arguments}");
            var r = await processes.RunAsync(cmd.FileName, cmd.Arguments, filesRoot, timeout, ct).ConfigureAwait(false);
            output.AppendLine(r.Output);
            if (r.TimedOut)
            {
                return new ProcessResult(-1, output.ToString(), true);
            }
            if (!step.SuccessCodes.Contains(r.ExitCode))
            {
                exit = r.ExitCode;
            }
        }
        return new ProcessResult(exit, output.ToString(), false);
    }

    private static string Tail(string text)
    {
        text = text.Trim();
        return text.Length <= MaxOutput ? text : "..." + text[^MaxOutput..];
    }

    /// <summary>
    /// Writes a file the server reads, all at once. On Windows, replacing a file fails while
    /// something has it open, and the server reads these files every few seconds (antivirus
    /// can briefly open them too), so a failed replace is tried again for up to a second.
    /// </summary>
    internal static void WriteAtomic(string path, string content)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, content);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 20)
            {
                Thread.Sleep(50);
            }
        }
    }

    private static void TryWriteAtomic(string path, string content)
    {
        try
        {
            WriteAtomic(path, content);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next step's progress, or the results, will do.
        }
    }

    private sealed class JobLog(string path, TimeProvider time)
    {
        public void Write(string message)
        {
            try
            {
                File.AppendAllText(path, $"{time.GetLocalNow():yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
            }
            catch (IOException)
            {
                // Logging must never stop a deployment.
            }
        }
    }
}
