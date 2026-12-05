using System.Windows;

namespace OpenDeploy.Desktop;

public partial class DeployWindow : Window
{
    public DeployWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Targets.Focus();
    }
}
