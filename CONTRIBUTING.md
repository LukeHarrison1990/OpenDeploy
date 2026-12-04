# Contributing

Thanks for helping. Here's how the project is put together and how to work on it.

## Setting up

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download) and an editor: Visual Studio 2022 or later, Rider, or VS Code with the C# Dev Kit.
2. Open `OpenDeploy.slnx`, or run `dotnet build OpenDeploy.slnx` from a terminal.
3. Run the tests with `dotnet test OpenDeploy.slnx`.

## Conventions

- **Warnings are errors** in the product projects, with the recommended .NET analysers turned on. Fix the warning rather than suppressing it, unless there's a clear reason to (and say why in a comment).
- **Package versions live in one place:** `Directory.Packages.props`. Add a `PackageReference` without a version in the project, and its version there.
- **Package files must stay compatible.** `package.yaml` files written by older versions, and by the PowerShell prototype, must keep loading. Add new keys rather than renaming old ones, and add a test with an example file.
- **Tests that use WinGet data** read real manifests from `tests/OpenDeploy.Core.Tests/Fixtures/winget`, laid out like the WinGet repository. Tests never touch the network: `FakeWinGet` stands in for GitHub and download sites.
- **Wording.** Messages are written for busy IT staff: plain words, what happened, and what to do about it.

## Pull requests

Every push and pull request is built and tested on Windows by GitHub Actions (`.github/workflows/ci.yml`). Please keep pull requests focused on one change, and include tests for new behaviour.
