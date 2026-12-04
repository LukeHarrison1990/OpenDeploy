// OpenDeploy runner service.
// A tiny Windows service that is copied to the target over ADMIN$, created and
// started remotely by the console, runs ODAgent.ps1 as LocalSystem, then stops
// itself. The console deletes the service and the folder afterwards.
//
// Built on the console machine with the csc.exe that ships with .NET Framework 4.x:
//   csc.exe /nologo /target:exe /platform:anycpu /out:ODRunner.exe /reference:System.ServiceProcess.dll ODRunner.cs

using System;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Text;
using System.Threading;

public class ODRunner : ServiceBase
{
    private Thread worker;
    private Process proc;

    public ODRunner()
    {
        ServiceName = "ODRunner";
        CanStop = true;
        AutoLog = false;
    }

    protected override void OnStart(string[] args)
    {
        worker = new Thread(Work);
        worker.IsBackground = true;
        worker.Start();
    }

    protected override void OnStop()
    {
        try
        {
            if (proc != null && !proc.HasExited) { proc.Kill(); }
        }
        catch { }
    }

    private void Work()
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        string results = Path.Combine(dir, "results.json");
        try
        {
            string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                                     @"WindowsPowerShell\v1.0\powershell.exe");
            string agent = Path.Combine(dir, "ODAgent.ps1");
            ProcessStartInfo psi = new ProcessStartInfo(ps,
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + agent + "\" -JobDir \"" + dir + "\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = dir;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;

            proc = Process.Start(psi);
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            proc.WaitForExit();

            try
            {
                File.WriteAllText(Path.Combine(dir, "agent-console.log"),
                    outTask.Result + Environment.NewLine + errTask.Result);
            }
            catch { }

            if (!File.Exists(results))
            {
                WriteFailure(results, "Agent exited with code " + proc.ExitCode +
                    " without writing results. See agent-console.log on the target.");
            }
        }
        catch (Exception ex)
        {
            WriteFailure(results, "Runner error: " + ex.Message);
        }
        finally
        {
            try { Stop(); } catch { }
        }
    }

    private static void WriteFailure(string path, string message)
    {
        try
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in message)
            {
                if (c == '\\') sb.Append("\\\\");
                else if (c == '"') sb.Append("\\\"");
                else if (c < 32) sb.Append(' ');
                else sb.Append(c);
            }
            string json = "{\"Status\":\"Failed\",\"Error\":\"" + sb.ToString() + "\",\"Steps\":[]}";
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, json);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
        catch { }
    }

    public static void Main()
    {
        ServiceBase.Run(new ODRunner());
    }
}
