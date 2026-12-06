using System.Windows;

namespace OpenDeploy.Desktop;

public partial class ConnectWindow : Window
{
    public ConnectWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => ServerBox.Focus();
    }
}
