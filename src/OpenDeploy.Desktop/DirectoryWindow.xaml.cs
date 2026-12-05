using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenDeploy.Presentation;

namespace OpenDeploy.Desktop;

public partial class DirectoryWindow : Window
{
    public DirectoryWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => SearchBox.Focus();
    }

    private DirectoryPickerViewModel? Model => DataContext as DirectoryPickerViewModel;

    // Double-click adds from the left...
    private void TreeItem_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        // The event bubbles up through every parent item; act only for the one clicked.
        if (sender is TreeViewItem { IsSelected: true } && !e.Handled)
        {
            e.Handled = true;
            Model?.AddCommand.Execute(null);
        }
    }

    private void Result_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Model?.AddCommand.Execute(null);
    }

    // ...and removes on the right.
    private void Chosen_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: ChosenComputer c } && Model is { } model)
        {
            foreach (var other in model.Chosen)
            {
                other.IsSelected = other == c;
            }
            model.RemoveCommand.Execute(null);
            e.Handled = true;
        }
    }
}
