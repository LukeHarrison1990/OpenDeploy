using System.Collections;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using OpenDeploy.Presentation;

namespace OpenDeploy.Desktop;

/// <summary>
/// Keeps each item's <see cref="ISelectable.IsSelected"/> in step with a list that lets several be
/// selected (Ctrl+click, Shift+click, Ctrl+A). Works with virtualised lists, where binding each
/// row's IsSelected would miss rows scrolled out of view.
/// </summary>
public static class SelectionSync
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(SelectionSync), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);

    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Selector selector)
        {
            selector.SelectionChanged -= OnSelectionChanged;
            if ((bool)e.NewValue)
            {
                selector.SelectionChanged += OnSelectionChanged;
            }
        }
    }

    private static void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        Mark(e.RemovedItems, false);
        Mark(e.AddedItems, true);
    }

    private static void Mark(IList items, bool selected)
    {
        foreach (var item in items)
        {
            if (item is ISelectable s)
            {
                s.IsSelected = selected;
            }
        }
    }
}

/// <summary>
/// Keeps a sorted list sorted as its rows change: sort the results by Status and each computer
/// moves into place as it finishes.
/// </summary>
public static class LiveSorting
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(LiveSorting), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);

    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

    private static readonly DependencyPropertyDescriptor ItemsSourceProperty =
        DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(ItemsControl));

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ItemsControl list)
        {
            return;
        }
        ItemsSourceProperty.RemoveValueChanged(list, OnItemsSourceChanged);
        if ((bool)e.NewValue)
        {
            ItemsSourceProperty.AddValueChanged(list, OnItemsSourceChanged);
            Apply(list);
        }
    }

    private static void OnItemsSourceChanged(object? sender, EventArgs e)
    {
        if (sender is ItemsControl list)
        {
            Apply(list);
        }
    }

    private static void Apply(ItemsControl list)
    {
        // With no properties named, the view re-sorts on whatever it's sorted by (the column clicked).
        if (list.ItemsSource is not null && CollectionViewSource.GetDefaultView(list.ItemsSource) is ICollectionViewLiveShaping { CanChangeLiveSorting: true } view)
        {
            view.IsLiveSorting = true;
            Follow(view as ICollectionView, view);
        }
        if (list is DataGrid grid)
        {
            grid.Sorting -= OnSorting;
            grid.Sorting += OnSorting;
        }
    }

    // After a column header is clicked, watch the property it sorts by.
    private static void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        if (sender is DataGrid grid)
        {
            _ = grid.Dispatcher.InvokeAsync(() =>
            {
                if (grid.ItemsSource is not null && CollectionViewSource.GetDefaultView(grid.ItemsSource) is ICollectionViewLiveShaping live)
                {
                    Follow(live as ICollectionView, live);
                }
            });
        }
    }

    private static void Follow(ICollectionView? view, ICollectionViewLiveShaping live)
    {
        if (view is null || !live.CanChangeLiveSorting)
        {
            return;
        }
        live.LiveSortingProperties.Clear();
        foreach (var sort in view.SortDescriptions)
        {
            live.LiveSortingProperties.Add(sort.PropertyName);
        }
        live.IsLiveSorting = true;
    }
}
