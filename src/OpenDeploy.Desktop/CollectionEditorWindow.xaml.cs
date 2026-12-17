using System.Windows;
using OpenDeploy.Presentation;

namespace OpenDeploy.Desktop;

public partial class CollectionEditorWindow : Window
{
    public CollectionEditorWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            // Show who's in it straight away.
            if (DataContext is CollectionEditorViewModel { PreviewCommand: { } preview } && preview.CanExecute(null))
            {
                preview.Execute(null);
            }
        };
    }
}
