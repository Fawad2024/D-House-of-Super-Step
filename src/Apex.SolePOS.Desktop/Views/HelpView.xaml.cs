using System.Windows.Controls;

namespace Apex.SolePOS.Desktop.Views;

public partial class HelpView
{
    public HelpView() => InitializeComponent();

    /// <summary>Each topic starts at its first step, also after reading a long one to the end.</summary>
    private void OnTopicChosen(object sender, SelectionChangedEventArgs e) => TopicText.ScrollToTop();
}
