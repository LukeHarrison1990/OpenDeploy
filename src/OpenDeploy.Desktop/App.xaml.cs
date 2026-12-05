using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using OpenDeploy.Client;
using OpenDeploy.Presentation;

namespace OpenDeploy.Desktop;

/// <summary>
/// Starts the console. Usage: OpenDeployConsole.exe [--endpoint pipe-name]
/// (the endpoint is only needed for testing against a server started with a different one).
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Buttons re-check whether they're enabled the WPF way (batched, held weakly).
        CommandRequery.Subscribe = h => CommandManager.RequerySuggested += h;
        CommandRequery.Unsubscribe = h => CommandManager.RequerySuggested -= h;
        CommandRequery.Raise = CommandManager.InvalidateRequerySuggested;

        var ui = new WpfUserInterface();
        AsyncCommand.UnhandledError = ex => ui.ShowMessage(ex.Message, "OpenDeploy", MessageKind.Error);
        DispatcherUnhandledException += OnUnhandledException;

        var endpoint = ServerClient.DefaultPipeName;
        var i = Array.FindIndex(e.Args, a => a.Equals("--endpoint", StringComparison.OrdinalIgnoreCase));
        if (i >= 0 && i + 1 < e.Args.Length)
        {
            endpoint = e.Args[i + 1];
        }
        var client = new ServerClient(endpoint);
        Exit += (_, _) => client.Dispose();

        var main = new MainViewModel(new Session(client, ui));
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
