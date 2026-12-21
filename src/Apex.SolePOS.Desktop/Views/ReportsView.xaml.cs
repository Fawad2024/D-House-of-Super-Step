using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Threading;
using Apex.SolePOS.Desktop.ViewModels;

namespace Apex.SolePOS.Desktop.Views;

public partial class ReportsView
{
    public ReportsView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is INotifyPropertyChanged old)
            {
                old.PropertyChanged -= OnViewModelChanged;
            }

            if (e.NewValue is INotifyPropertyChanged now)
            {
                now.PropertyChanged += OnViewModelChanged;
            }
        };
    }

    /// <summary>A click on a column heading sorts the whole report (not only the page on the screen), with the totals staying last.</summary>
    private void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (DataContext is ReportsViewModel model && e.Column.SortMemberPath is { Length: > 2 } path && int.TryParse(path.AsSpan(1, path.Length - 2), out var column))
        {
            model.SortByColumn(column);
        }
    }

    /// <summary>The grid's columns are made again for each page, so the sort arrow is put back on the sorted column.</summary>
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ReportsViewModel.PageTable) || sender is not ReportsViewModel model)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (model.SortColumn >= 0 && model.SortColumn < Table.Columns.Count)
            {
                Table.Columns[model.SortColumn].SortDirection = model.SortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending;
            }
        });
    }
}
