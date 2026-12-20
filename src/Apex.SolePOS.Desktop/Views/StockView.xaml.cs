using System.Windows;
using System.Windows.Threading;
using Apex.SolePOS.Desktop.ViewModels;

namespace Apex.SolePOS.Desktop.Views;

public partial class StockView
{
    public StockView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is StockViewModel old)
        {
            old.SearchRequested -= OnSearchRequested;
        }

        if (e.NewValue is StockViewModel model)
        {
            model.SearchRequested += OnSearchRequested;
        }
    }

    private void OnSearchRequested(object? sender, EventArgs e) => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    });
}
