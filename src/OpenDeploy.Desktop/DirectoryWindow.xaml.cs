using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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

    // Ctrl+click and Shift+click select several items in the tree (WPF's tree only selects one).
    private void Tree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Model is not { } model || e.ClickCount > 1)
        {
            return;
        }
        // The item clicked, unless it was its expand arrow.
        for (var element = e.OriginalSource as DependencyObject; element is not null && element != sender; element = ParentOf(element))
        {
            if (element is ToggleButton)
            {
                return;
            }
            if (element is TreeViewItem { DataContext: DirectoryNode node })
            {
                var control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
                var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                model.Click(node, control, shift);
                if (control || shift)
                {
                    // Leave the tree's own selection (and focus, which would select) where it is: the marks show what's selected.
                    e.Handled = true;
                }
                return;
            }
        }
    }

    private static DependencyObject? ParentOf(DependencyObject element) =>
        element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);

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
