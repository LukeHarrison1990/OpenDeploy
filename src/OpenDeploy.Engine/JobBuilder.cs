using OpenDeploy.Core.Packages;
using OpenDeploy.Protocol;

namespace OpenDeploy.Engine;

/// <summary>Turns an expanded package into the job.json the runner reads.</summary>
public static class JobBuilder
{
    public static Job Build(ExpandedPackage package, string runId)
    {
        var p = package.Package.Definition;
        return new Job
        {
            RunId = runId,
            PackageName = package.Package.Name,
            PackageVersion = p.Version,
            StepTimeoutMinutes = p.Options.StepTimeoutMinutes ?? 60,
            Conditions = p.Conditions.Select(ToJob).ToList(),
            ContinueAfterFailure = package.ContinueAfterFailure,
            Steps = package.Steps.Select(s => new JobStep
            {
                Index = s.Index,
                Unit = s.Unit,
                Name = string.IsNullOrEmpty(s.Step.Name) ? s.Step.Type : s.Step.Name,
                Type = s.Step.Type,
                Package = s.PackageName,
                FilesRoot = $"files\\{s.FilesIndex}",
                ContinueOnError = s.Step.ErrorMode == ErrorMode.Continue,
                TimeoutMinutes = s.Step.TimeoutMinutes,
                SuccessCodes = [.. s.Step.EffectiveSuccessCodes],
                Conditions = s.Conditions.Select(ToJob).ToList(),
                File = s.JobFile,
                Parameters = s.Step.Parameters,
                Command = s.Step.Command,
                Script = s.Step.Script,
                Source = s.JobSource,
                Destination = s.Step.Destination,
                Application = [.. s.Step.Application],
                DelaySeconds = s.Step.DelaySeconds,
                Seconds = s.Step.Seconds,
                Text = s.Step.Text,
            }).ToList(),
        };
    }

    private static JobCondition ToJob(Condition c) => new()
    {
        Type = c.Type,
        Value = [.. c.Value],
        MinVersion = c.MinVersion,
        MaxVersion = c.MaxVersion,
        ProductType = [.. c.ProductType],
        NameLike = c.NameLike,
        Release = [.. c.Release],
        State = c.State,
        Path = c.Path,
        ValueName = c.ValueName,
        CompareValue = c.CompareValue,
        Version = c.Version,
        Name = [.. c.Name],
        Script = c.Script,
    };
}
