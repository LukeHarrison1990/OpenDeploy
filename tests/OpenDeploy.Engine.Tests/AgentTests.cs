using OpenDeploy.Agent;
using OpenDeploy.Protocol;

namespace OpenDeploy.Engine.Tests;

public sealed class AgentTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTargetSystem _system = new();
    private readonly FakeProcessRunner _processes = new();

    public void Dispose() => _dir.Dispose();

    private async Task<RunResult> Run(Job job)
    {
        Directory.CreateDirectory(_dir.Combine("files", "0"));
        await File.WriteAllTextAsync(_dir.Combine(JobFiles.Job), ProtocolJson.Serialize(job));
        var result = await new JobAgent(_system, _processes).RunAsync(_dir.Path);
        // results.json must match what was returned
        var saved = ProtocolJson.ReadResult(await File.ReadAllTextAsync(_dir.Combine(JobFiles.Results)));
        Assert.Equal(result.Status, saved!.Status);
        return result;
    }

    private static JobStep Cmd(int index, string command, bool continueOnError = false, params JobCondition[] conditions) =>
        new() { Index = index, Name = $"Step {index + 1}", Type = "Command", Command = command, ContinueOnError = continueOnError, Conditions = [.. conditions] };

    private static Job JobOf(params JobStep[] steps) => new() { RunId = "test", PackageName = "Test", Steps = [.. steps] };

    [Fact]
    public async Task Runs_every_step_and_succeeds()
    {
        var r = await Run(JobOf(Cmd(0, "echo one"), Cmd(1, "echo two")));
        Assert.Equal(RunStatus.Success, r.Status);
        Assert.Equal(new[] { StepStatus.Success, StepStatus.Success }, r.Steps.Select(s => s.Status));
        Assert.Equal(2, _processes.Calls.Count);
        Assert.Contains("echo two", await File.ReadAllTextAsync(_dir.Combine("step2.cmd")), StringComparison.Ordinal);
        Assert.True(File.Exists(_dir.Combine(JobFiles.Progress)));
        Assert.Contains("Finished: Success", await File.ReadAllTextAsync(_dir.Combine(JobFiles.Log)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_step_stops_the_package()
    {
        _processes.ExitCodes["boom"] = 5;
        var r = await Run(JobOf(Cmd(0, "boom"), Cmd(1, "echo never")));
        Assert.Equal(RunStatus.Failed, r.Status);
        Assert.Single(r.Steps);
        Assert.Equal(5, r.Steps[0].ExitCode);
        Assert.Contains("Step 1", r.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Continue_on_error_finishes_with_a_warning()
    {
        _processes.ExitCodes["boom"] = 5;
        var r = await Run(JobOf(Cmd(0, "boom", continueOnError: true), Cmd(1, "echo after")));
        Assert.Equal(RunStatus.Warning, r.Status);
        Assert.Equal(new[] { StepStatus.Failed, StepStatus.Success }, r.Steps.Select(s => s.Status));
    }

    [Fact]
    public async Task Exit_3010_succeeds_and_flags_a_restart()
    {
        _processes.ExitCodes["needs-restart"] = 3010;
        var r = await Run(JobOf(Cmd(0, "needs-restart")));
        Assert.Equal(RunStatus.Success, r.Status);
        Assert.True(r.RebootRequired);
    }

    [Fact]
    public async Task Unmet_package_conditions_skip_everything()
    {
        _system.Architecture = "arm64";
        var job = JobOf(Cmd(0, "echo"));
        job.Conditions.Add(new JobCondition { Type = "Architecture", Value = ["x64"] });
        var r = await Run(job);
        Assert.Equal(RunStatus.Skipped, r.Status);
        Assert.Empty(r.Steps);
        Assert.Empty(_processes.Calls);
        Assert.Contains("arm64", r.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unmet_step_conditions_skip_only_that_step()
    {
        _system.LoggedOn = true;
        var r = await Run(JobOf(Cmd(0, "echo first", conditions: new JobCondition { Type = "LoggedOnUser", State = "NotLoggedOn" }), Cmd(1, "echo second")));
        Assert.Equal(RunStatus.Success, r.Status);
        Assert.Equal(new[] { StepStatus.Skipped, StepStatus.Success }, r.Steps.Select(s => s.Status));
    }

    [Fact]
    public async Task Reboot_step_asks_to_resume_at_the_next_step()
    {
        var job = JobOf(Cmd(0, "echo before"), new JobStep { Index = 1, Name = "Restart", Type = "Reboot", DelaySeconds = 5 }, Cmd(2, "echo after"));
        var r = await Run(job);
        Assert.Equal(RunStatus.RebootPending, r.Status);
        Assert.Equal(2, r.NextStep);
        Assert.Equal(new[] { 5 }, _system.Restarts);
        Assert.Single(_processes.Calls);

        job.StartAtStep = 2;
        var resumed = await Run(job);
        Assert.Equal(RunStatus.Success, resumed.Status);
        Assert.Equal(2, Assert.Single(resumed.Steps).Index);
    }

    [Fact]
    public async Task Install_runs_msiexec_silently_with_a_log()
    {
        Directory.CreateDirectory(_dir.Combine("files", "0"));
        await File.WriteAllTextAsync(_dir.Combine("files", "0", "app.msi"), "msi");
        var r = await Run(JobOf(new JobStep { Name = "Install", Type = "Install", File = "app.msi", Parameters = "ALLUSERS=1" }));
        Assert.Equal(RunStatus.Success, r.Status);
        var call = Assert.Single(_processes.Calls);
        Assert.Contains("msiexec.exe", call, StringComparison.Ordinal);
        Assert.Contains("/qn /norestart /l*v", call, StringComparison.Ordinal);
        Assert.EndsWith("ALLUSERS=1", call, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_installer_fails_clearly()
    {
        var r = await Run(JobOf(new JobStep { Name = "Install", Type = "Install", File = "missing.exe" }));
        Assert.Equal(RunStatus.Failed, r.Status);
        Assert.Contains("missing.exe", r.Steps[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task File_copy_copies_matching_files()
    {
        Directory.CreateDirectory(_dir.Combine("files", "0", "config"));
        await File.WriteAllTextAsync(_dir.Combine("files", "0", "config", "a.ini"), "a");
        await File.WriteAllTextAsync(_dir.Combine("files", "0", "config", "b.txt"), "b");
        var dest = _dir.Combine("dest");
        var r = await Run(JobOf(new JobStep { Name = "Copy", Type = "FileCopy", Source = "config\\*.ini", Destination = dest }));
        Assert.Equal(RunStatus.Success, r.Status);
        Assert.Equal(new[] { "a.ini" }, Directory.GetFiles(dest).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Uninstall_removes_every_match_and_is_happy_when_nothing_matches()
    {
        _system.Apps.Add(new InstalledApp("{11111111-2222-3333-4444-555555555555}", "Java 8 Update 401", "8.0.4010", "MsiExec.exe /X{...}", null, true));
        _system.Apps.Add(new InstalledApp("Java8x86", "Java 8 Update 401 (32-bit)", "8.0.4010", "\"C:\\Java\\uninstall.exe\"", "\"C:\\Java\\uninstall.exe\" /s", false));
        var r = await Run(JobOf(new JobStep { Name = "Remove", Type = "Uninstall", Application = ["Java 8 Update*"] }));
        Assert.Equal(RunStatus.Success, r.Status);
        var calls = _processes.Calls.ToArray();
        Assert.Contains(calls, c => c.Contains("/x {11111111-2222-3333-4444-555555555555} /qn", StringComparison.Ordinal));
        Assert.Contains(calls, c => c.StartsWith("C:\\Java\\uninstall.exe /s", StringComparison.Ordinal));

        _system.Apps.Clear();
        var none = await Run(JobOf(new JobStep { Name = "Remove", Type = "Uninstall", Application = ["Java 8 Update*"] }));
        Assert.Equal(RunStatus.Success, none.Status);
        Assert.Contains("nothing to do", none.Steps[0].Output, StringComparison.Ordinal);
    }
}

public class ConditionTests
{
    private readonly FakeTargetSystem _system = new();
    private ConditionEvaluator Evaluator => new(_system, new FakeProcessRunner());

    private bool Passes(JobCondition c) => Evaluator.EvaluateAsync(c, CancellationToken.None).GetAwaiter().GetResult().Passed;

    [Theory]
    [InlineData(null, true)]           // not installed
    [InlineData("158.0.8000.1", true)] // older
    [InlineData("158.0.8127.108", false)]
    [InlineData("159.0", false)]       // newer
    public void Not_installed_or_older(string? installed, bool expected)
    {
        if (installed is not null)
        {
            _system.Apps.Add(new InstalledApp("Google Chrome", "Google Chrome", installed, null, null, false));
        }
        _system.Apps.Add(new InstalledApp("GitHub", "GitHub Desktop", "999", null, null, false));
        Assert.Equal(expected, Passes(new JobCondition
        {
            Type = "Application", Name = ["Google Chrome", "Google Chrome *", "Google Chrome.*"], State = "NotInstalledOrOlder", Version = "158.0.8127.108",
        }));
    }

    [Fact]
    public void Operating_system()
    {
        _system.Os = new OsInfo("10.0.19045", "Windows 10 Enterprise", "Workstation");
        Assert.True(Passes(new JobCondition { Type = "OS", MinVersion = "10.0.19041", ProductType = ["Workstation"] }));
        Assert.False(Passes(new JobCondition { Type = "OS", MinVersion = "10.0.22000" }));
        Assert.False(Passes(new JobCondition { Type = "OS", ProductType = ["Server", "DomainController"] }));
        Assert.True(Passes(new JobCondition { Type = "OS", NameLike = "*Enterprise*" }));
    }

    [Fact]
    public void Windows_releases()
    {
        _system.Os = new OsInfo("10.0.22631", "Windows 11 Pro", "Workstation");
        Assert.True(Passes(new JobCondition { Type = "OS", Release = ["Windows10", "Windows11"] }));
        Assert.False(Passes(new JobCondition { Type = "OS", Release = ["Windows10"] }));
        _system.Os = new OsInfo("10.0.20348", "Windows Server 2022 Standard", "Server");
        Assert.True(Passes(new JobCondition { Type = "OS", Release = ["Server2022"] }));
        Assert.False(Passes(new JobCondition { Type = "OS", Release = ["Windows11"] }));
    }

    [Fact]
    public void Files_and_registry()
    {
        _system.FileVersions[@"C:\App\app.exe"] = "2.5.0.0";
        Assert.True(Passes(new JobCondition { Type = "File", Path = @"C:\App\app.exe", State = "VersionLessThan", Version = "3.0" }));
        Assert.True(Passes(new JobCondition { Type = "File", Path = @"C:\App\other.exe", State = "VersionLessThan", Version = "3.0" }));   // missing counts as older
        Assert.False(Passes(new JobCondition { Type = "File", Path = @"C:\App\other.exe", State = "Exists" }));

        _system.Registry[@"HKLM:\SOFTWARE\Contoso|Ring"] = new RegistryLookup(true, true, "Pilot");
        Assert.True(Passes(new JobCondition { Type = "Registry", Path = @"HKLM:\SOFTWARE\Contoso", ValueName = "Ring", State = "Equals", CompareValue = "pilot" }));
        Assert.False(Passes(new JobCondition { Type = "Registry", Path = @"HKLM:\SOFTWARE\Contoso", ValueName = "Missing", State = "Exists" }));
    }

    [Fact]
    public void Unknown_types_fail_safe()
    {
        Assert.False(Passes(new JobCondition { Type = "Moon", State = "Full" }));
    }
}

public class StepCommandTests
{
    [Theory]
    [InlineData("setup.msi", "C:\\Windows\\System32\\msiexec.exe")]
    [InlineData("fix.msp", "C:\\Windows\\System32\\msiexec.exe")]
    [InlineData("kb.msu", "C:\\Windows\\System32\\wusa.exe")]
    [InlineData("run.cmd", "C:\\Windows\\System32\\cmd.exe")]
    [InlineData("setup.exe", "setup.exe")]
    public void Install_programs(string file, string expectedProgram)
    {
        var cmd = StepCommands.Install("C:\\Windows", file, "/S", "log.txt");
        Assert.Equal(expectedProgram.Replace('\\', Path.DirectorySeparatorChar), cmd.FileName.Replace('\\', Path.DirectorySeparatorChar));
        Assert.EndsWith("/S", cmd.Arguments.TrimEnd('"'), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\uninst.exe\" /S", "C:\\Program Files\\App\\uninst.exe", "/S")]
    [InlineData("C:\\Program Files\\App\\uninst.exe /S", "C:\\Program Files\\App\\uninst.exe", "/S")]
    [InlineData("C:\\Tools\\remove.exe", "C:\\Tools\\remove.exe", "")]
    public void Splits_command_lines(string commandLine, string program, string args)
    {
        Assert.Equal((program, args), StepCommands.Split(commandLine));
    }

    [Fact]
    public void Apps_without_an_uninstall_command_are_left_alone()
    {
        Assert.Null(StepCommands.Uninstall("C:\\Windows", new InstalledApp("X", "X", null, null, null, false), null));
    }
}
