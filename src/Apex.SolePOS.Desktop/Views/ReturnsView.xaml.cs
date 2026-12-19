using System.Windows.Controls;
using System.Windows.Input;
using Apex.SolePOS.Desktop.ViewModels;

namespace Apex.SolePOS.Desktop.Views;

public partial class ReturnsView : UserControl
{
    public ReturnsView() => InitializeComponent();

    // Double-clicking a row is handled here: the rows themselves take the mouse clicks, so an input binding on the
    // list would never see the double click.
    private void OnMatchDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is ReturnsViewModel page && page.OpenSaleCommand.CanExecute(null))
        {
            page.OpenSaleCommand.Execute(null);
        }
    }

    private void OnOptionDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is ReturnsViewModel page)
        {
            page.AddReplacementCommand.Execute(null);
        }
    }
}
