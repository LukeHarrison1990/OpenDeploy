using System.Windows;

namespace OpenDeploy.Desktop;

public partial class GroupEditorWindow : Window
{
    public GroupEditorWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => NameBox.Focus();
    }
}
