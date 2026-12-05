using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using OpenDeploy.Presentation;

namespace OpenDeploy.Desktop;

public partial class MainWindow : Window
{
    private readonly MainViewModel _model;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _ticking;

    public MainWindow(MainViewModel model)
    {
        _model = model;
        DataContext = model;
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            await _model.StartAsync().ConfigureAwait(true);
            _timer.Start();
        };
        _timer.Tick += async (_, _) =>
        {
            // Skip a tick if the last one is still waiting on the server.
            if (_ticking)
            {
                return;
            }
            _ticking = true;
            try
            {
                await _model.TickAsync().ConfigureAwait(true);
            }
            finally
            {
                _ticking = false;
            }
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _timer.Stop();
        base.OnClosing(e);
    }

    private void PackageRow_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && _model.Packages.DeployCommand.CanExecute(null))
        {
            _model.Packages.DeployCommand.Execute(null);
            e.Handled = true;
        }
    }
}
