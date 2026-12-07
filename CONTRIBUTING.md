# Contributing

Thanks for helping. Here's how the project is put together and how to work on it.

## Setting up

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download) and an editor: Visual Studio 2022 or later, Rider, or VS Code with the C# Dev Kit.
2. Open `OpenDeploy.slnx`, or run `dotnet build OpenDeploy.slnx` from a terminal.
3. Run the tests with `dotnet test OpenDeploy.slnx`.
4. To deploy for real, build everything with `.\build.ps1`, which puts `opendeploy.exe` and the runners in `artifacts\opendeploy`. The runners use Native AOT, which needs the Visual Studio "Desktop development with C++" workload; `.\build.ps1 -NoAot` works without it.

## Testing on real computers

Use test machines you can rebuild. A few things help:

- `opendeploy deploy <package> <computer> --keep-files` leaves the job folder at `\\<computer>\ADMIN$\OpenDeploy\<id>`, with `job.json`, `agent.log`, `results.json` and any Windows Installer logs.
- `ODRunner.exe run <job folder>` runs a job folder directly on the machine you're on (as administrator), without the service.
- `opendeploy history <id> <computer>` shows each step's exit code and output.

## Conventions

- **Warnings are errors** in the product projects, with the recommended .NET analysers turned on. Fix the warning rather than suppressing it, unless there's a clear reason to (and say why in a comment).
- **Package versions live in one place:** `Directory.Packages.props`. Add a `PackageReference` without a version in the project, and its version there.
- **Package files must stay compatible.** `package.yaml` files written by older versions, and by the original PowerShell prototype, must keep loading. Add new keys rather than renaming old ones, and add a test with an example file.
- **Tests never touch the network or the machine.** Package library tests read real manifests from `tests/OpenDeploy.Core.Tests/Fixtures/winget`, with `FakeWinGet` standing in for GitHub and download sites. Engine tests use `FakeRemoteHost`, a pretend computer whose `ADMIN$` is a temporary folder and whose "service" runs the real agent against `FakeTargetSystem`. Server tests start the real server on a Unix socket in a temporary folder and use the real client, with the same simulated computers.

The console keeps its logic in `OpenDeploy.Presentation` (plain .NET, no WPF), tested against a simulated server and a simulated user who answers dialogs. `OpenDeploy.Desktop` holds only XAML and a little glue, and builds on Windows only.
- **The runner must stay Native AOT-compatible.** `OpenDeploy.Protocol` and `OpenDeploy.Agent` are marked `IsAotCompatible`, so the build warns about anything that would break it: no reflection-based JSON, no dynamic code.
- **Wording.** Messages are written for busy IT staff: plain words, what happened, and what to do about it.

## Pull requests

Every push and pull request is built and tested on Windows by GitHub Actions (`.github/workflows/ci.yml`). Please keep pull requests focused on one change, and include tests for new behaviour.
