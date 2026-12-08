using System.Windows;
using System.Windows.Input;
using OpenDeploy.Presentation;

namespace OpenDeploy.Desktop;

public partial class MoveToFolderWindow : Window
{
    public MoveToFolderWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Folders.Focus();
    }

    private void Folders_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MoveToFolderViewModel { Choice: not null } model && model.MoveCommand.CanExecute(null))
        {
            model.MoveCommand.Execute(null);
        }
    }
}
