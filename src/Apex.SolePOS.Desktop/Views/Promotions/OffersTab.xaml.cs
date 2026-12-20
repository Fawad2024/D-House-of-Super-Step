using System.Windows;
using System.Windows.Controls;

namespace Apex.SolePOS.Desktop.Views;

public partial class OffersTab : UserControl
{
    public OffersTab() => InitializeComponent();

    /// <summary>A form that opens starts at its top, not where the last one was left.</summary>
    private void OnFormShown(object sender, DependencyPropertyChangedEventArgs e) => FormScroll.ScrollToHome();
}
