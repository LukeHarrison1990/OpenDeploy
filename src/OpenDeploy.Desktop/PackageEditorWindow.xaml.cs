using System.ComponentModel;
using System.Windows;
using OpenDeploy.Presentation;

namespace OpenDeploy.Desktop;

public partial class PackageEditorWindow : Window
{
    public PackageEditorWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => NameBox.Focus();
    }

    /// <summary>Cancel, Escape or the close button: ask first if there are unsaved changes.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (DialogResult != true && DataContext is PackageEditorViewModel editor && !editor.ConfirmClose())
        {
            e.Cancel = true;
        }
        base.OnClosing(e);
    }
}
