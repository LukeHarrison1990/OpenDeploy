using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using OpenDeploy.Presentation;

namespace OpenDeploy.Desktop;

/// <summary>
/// The Packages screen's tree: dragging packages and folders into folders, and the keyboard
/// (Right and Left open and close folders, Ctrl+Up and Ctrl+Down reorder a package).
/// </summary>
public partial class MainWindow
{
    private const string DragFormat = "OpenDeploy.PackageRows";
    private Point? _dragStart;
    private PackageListRow? _pressedRow;
    private bool _keepSelection;
    private PackageListRow? _dropMarked;

    private PackagesViewModel Packages => _model.Packages;

    private static PackageListRow? RowAt(object source)
    {
        for (var element = source as DependencyObject; element is not null; element = element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is ButtonBase)
            {
                return null;   // the chevron: a click, not a drag
            }
            if (element is DataGridRow row)
            {
                return row.Item as PackageListRow;
            }
        }
        return null;
    }

    private void Packages_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pressedRow = RowAt(e.OriginalSource);
        _dragStart = _pressedRow is null ? null : e.GetPosition(PackageGrid);
        // Pressing on one of several selected rows (without Ctrl or Shift) may start dragging
        // them all, so don't let the grid select just this one yet.
        _keepSelection = _pressedRow is { IsSelected: true } && Keyboard.Modifiers == ModifierKeys.None && PackageGrid.SelectedItems.Count > 1;
        if (_keepSelection)
        {
            e.Handled = true;
        }
    }

    private void Packages_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_keepSelection && _pressedRow is not null)
        {
            // It was a click after all: select just that row.
            PackageGrid.SelectedItems.Clear();
            PackageGrid.SelectedItem = _pressedRow;
        }
        _keepSelection = false;
        _dragStart = null;
    }

    private void Packages_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        var moved = e.GetPosition(PackageGrid) - start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }
        _dragStart = null;
        _keepSelection = false;
        var rows = PackageGrid.SelectedItems.OfType<PackageListRow>().ToList();
        if (_pressedRow is not null && !rows.Contains(_pressedRow))
        {
            rows = [_pressedRow];
        }
        // In the list's order, so packages keep their order when they land.
        rows = [.. rows.OrderBy(r => Packages.Items.IndexOf(r))];
        if (rows.Count > 0)
        {
            DragDrop.DoDragDrop(PackageGrid, new DataObject(DragFormat, rows), DragDropEffects.Move);
        }
        MarkDrop(null, false);
    }

    private static List<PackageListRow>? Dragged(DragEventArgs e) =>
        e.Data.GetDataPresent(DragFormat) ? e.Data.GetData(DragFormat) as List<PackageListRow> : null;

    private void Packages_DragOver(object sender, DragEventArgs e)
    {
        var dragged = Dragged(e);
        var target = RowAt(e.OriginalSource);
        var ok = dragged is not null && Packages.CanDrop(dragged, target);
        e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
        MarkDrop(ok ? target : null, ok && target is PackageRow { Folder: not null } && Packages.SortColumn is null);
        AutoScroll(e);
        e.Handled = true;
    }

    private void Packages_DragLeave(object sender, DragEventArgs e) => MarkDrop(null, false);

    private async void Packages_Drop(object sender, DragEventArgs e)
    {
        MarkDrop(null, false);
        if (Dragged(e) is { } dragged)
        {
            e.Handled = true;
            await Packages.DropAsync(dragged, RowAt(e.OriginalSource)).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Clicking a column heading sorts within each folder (the view model does it, so folders
    /// stay above their packages); the third click goes back to folder order.
    /// </summary>
    private void Packages_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        Packages.Sort(e.Column.SortMemberPath);
        foreach (var column in PackageGrid.Columns)
        {
            column.SortDirection = column.SortMemberPath != Packages.SortColumn ? null
                : Packages.SortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        }
    }

    /// <summary>Shows where a drop would land: into a folder, or just above a package in a folder.</summary>
    private void MarkDrop(PackageListRow? target, bool before)
    {
        if (_dropMarked is not null && !ReferenceEquals(_dropMarked, target))
        {
            _dropMarked.IsDropTarget = false;
            _dropMarked.IsDropBefore = false;
        }
        _dropMarked = target;
        if (target is not null)
        {
            target.IsDropTarget = !before && target is FolderRow or PackageRow { Folder: not null };
            target.IsDropBefore = before;
        }
    }

    /// <summary>Scrolls the list when dragging near its top or bottom edge.</summary>
    private void AutoScroll(DragEventArgs e)
    {
        var y = e.GetPosition(PackageGrid).Y;
        if (FindScrollViewer(PackageGrid) is not { } scroller)
        {
            return;
        }
        if (y < 40)
        {
            scroller.LineUp();
        }
        else if (y > PackageGrid.ActualHeight - 20)
        {
            scroller.LineDown();
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer viewer)
            {
                return viewer;
            }
            if (FindScrollViewer(child) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    private void Packages_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        switch (e.Key)
        {
            case Key.Up when ctrl && Packages.MoveUpCommand.CanExecute(null):
                Packages.MoveUpCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Down when ctrl && Packages.MoveDownCommand.CanExecute(null):
                Packages.MoveDownCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Right when Packages.Selected is FolderRow { IsExpanded: false } folder:
                Packages.SetExpanded(folder.Name, true);
                e.Handled = true;
                break;
            case Key.Left when Packages.Selected is FolderRow { IsExpanded: true } folder:
                Packages.SetExpanded(folder.Name, false);
                e.Handled = true;
                break;
            case Key.Left when Packages.Selected is PackageRow { Folder: { } parent }:
                Packages.Select(parent, group: true);
                e.Handled = true;
                break;
            case Key.Left when Packages.Selected is FolderRow { Folder.Parent: { } parent }:
                Packages.Select(parent, group: true);
                e.Handled = true;
                break;
        }
        if (e.Handled && Packages.Selected is { } selected)
        {
            PackageGrid.ScrollIntoView(selected);
        }
    }
}
