# PowerShell prototype

`powershell/` is the first working version of OpenDeploy, written as a PowerShell module with a WPF console. It proved out the design: the agentless push over `ADMIN$`, the package format, conditions, nested packages, restart-and-resume, and the WinGet package library.

It's kept here as a reference while the console is ported to C#, and because it still works. It reads and writes the same `package.yaml` files in `C:\ProgramData\OpenDeploy\Packages` and the same history files, so its GUI shows packages and deployments made with the new command-line tool.

See `powershell/README.md` for how to use it. It isn't developed further; new work goes into `src/`.
