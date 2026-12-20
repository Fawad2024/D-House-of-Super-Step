using System.Windows;
using System.Windows.Controls;

namespace Apex.SolePOS.Desktop.Views;

public partial class PayTab : UserControl
{
    public PayTab() => InitializeComponent();

    /// <summary>The question to take something back stands at the top: it is brought into view wherever the page was scrolled to.</summary>
    private void OnQuestionShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Dispatcher.BeginInvoke(() => PayScroll.ScrollToHome());
        }
    }
}
