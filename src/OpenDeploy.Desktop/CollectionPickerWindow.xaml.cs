using System.Windows;

namespace OpenDeploy.Desktop;

public partial class CollectionPickerWindow : Window
{
    public CollectionPickerWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Search.Focus();
    }
}
