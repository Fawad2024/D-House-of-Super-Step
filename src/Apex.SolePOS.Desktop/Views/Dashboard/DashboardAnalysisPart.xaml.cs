using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Apex.SolePOS.Desktop.ViewModels;

namespace Apex.SolePOS.Desktop.Views;

public partial class DashboardAnalysisPart
{
    public DashboardAnalysisPart()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is DashboardViewModel model)
            {
                // Grid columns are not part of the visual tree, so they cannot bind to the page.
                SoldColumn.Visibility = SalesColumn.Visibility = model.SeesArticleSales ? Visibility.Visible : Visibility.Collapsed;
                ProfitColumn.Visibility = model.SeesArticleProfit ? Visibility.Visible : Visibility.Collapsed;
            }
        };
    }

    /// <summary>At the end of a table the mouse wheel goes on scrolling the page.</summary>
    private void OnGridWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not DataGrid grid || Find<ScrollViewer>(grid) is not { } inner
            || (e.Delta > 0 ? inner.VerticalOffset > 0 : inner.VerticalOffset < inner.ScrollableHeight))
        {
            return;
        }

        e.Handled = true;
        RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = grid });
    }

    private static T? Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as T ?? Find<T>(child)) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
