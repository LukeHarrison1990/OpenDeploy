using System.Windows;

namespace OpenDeploy.Desktop;

public partial class AddComputersWindow : Window
{
    public AddComputersWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Names.Focus();
    }
}
