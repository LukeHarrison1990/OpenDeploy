using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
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
        _model.NoticeAdded += (_, _) => FlashIfInBackground();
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

    /// <summary>Double-clicking a folder opens or closes it; a package opens in the editor.</summary>
    private void PackageRow_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }
        if ((sender as FrameworkElement)?.DataContext is FolderRow folder)
        {
            _model.Packages.Toggle(folder.Name);
            e.Handled = true;
        }
        else if (_model.Packages.EditCommand.CanExecute(null))
        {
            _model.Packages.EditCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Double-clicking a computer under Software shows it on the Computers tab.</summary>
    private void InstallRow_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && _model.Inventory.ShowSoftwareComputerCommand.CanExecute(null))
        {
            _model.Inventory.ShowSoftwareComputerCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>The + button above the collections opens its menu.</summary>
    private void NewCollectionMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.DataContext = button.DataContext;
            menu.IsOpen = true;
        }
    }

    /// <summary>When a deployment finishes and the console isn't in front, flash its taskbar button until it is.</summary>
    private void FlashIfInBackground()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (IsActive || handle == 0)
        {
            return;
        }
        var info = new FlashInfo
        {
            Size = (uint)Marshal.SizeOf<FlashInfo>(),
            Window = handle,
            Flags = FlashAll | FlashUntilForeground,
            Count = 0,
            Timeout = 0,
        };
        _ = FlashWindowEx(ref info);
    }

    private const uint FlashAll = 3;
    private const uint FlashUntilForeground = 12;

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlashWindowEx(ref FlashInfo info);
}
