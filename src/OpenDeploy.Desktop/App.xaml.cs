using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using OpenDeploy.Client;
using OpenDeploy.Presentation;

namespace OpenDeploy.Desktop;

/// <summary>
/// Starts the console, connected to the server it used last: this computer's, or one on the
/// network. Usage: OpenDeployConsole.exe [--endpoint pipe-name] (only for testing against a
/// server started with a different pipe).
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Run as an administrator only to copy PDQ Deploy's database for the console that started it.
        if (e.Args.Length == 2 && e.Args[0] == PdqDeployLocal.CopySwitch)
        {
            var code = 0;
            try
            {
                PdqDeployLocal.CopyDatabase(e.Args[1]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                code = 1;
            }
            Shutdown(code);
            return;
        }

        // Buttons re-check whether they're enabled the WPF way (batched, held weakly).
        CommandRequery.Subscribe = h => CommandManager.RequerySuggested += h;
        CommandRequery.Unsubscribe = h => CommandManager.RequerySuggested -= h;
        CommandRequery.Raise = CommandManager.InvalidateRequerySuggested;

        var ui = new WpfUserInterface();
        AsyncCommand.UnhandledError = ex => ui.ShowMessage(ex.Message, "OpenDeploy", MessageKind.Error);
        DispatcherUnhandledException += OnUnhandledException;

        var i = Array.FindIndex(e.Args, a => a.Equals("--endpoint", StringComparison.OrdinalIgnoreCase));
        var testEndpoint = i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null;
        var connections = new ConnectionStore();
        var remembered = testEndpoint is null ? connections.Load() : new ConnectionSettings();
        var client = testEndpoint is null ? connections.Open(remembered) : new ServerClient(testEndpoint);

        var session = new Session(client, ui)
        {
            InstallerReader = new WindowsInstallerDetails(),
            PdqDeploy = new PdqDeployLocal(),
            Connections = testEndpoint is null ? connections : null,
            Updater = testEndpoint is null ? new Updater() : null,
        };
        session.UseRemembered(remembered.Server);
        Exit += (_, _) => (session.Server as IDisposable)?.Dispose();
        var main = new MainViewModel(session);
        MainWindow = new MainWindow(main);
        MainWindow.Show();
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show($"Something went wrong:\n\n{e.Exception.Message}\n\nThe console will carry on. Deployments run in the OpenDeploy Server, so they aren't affected.",
            "OpenDeploy", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
