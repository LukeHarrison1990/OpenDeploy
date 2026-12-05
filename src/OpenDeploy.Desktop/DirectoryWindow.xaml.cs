using System.Windows;

namespace OpenDeploy.Desktop;

public partial class DirectoryWindow : Window
{
    public DirectoryWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => SearchBaseBox.Focus();
    }
}
