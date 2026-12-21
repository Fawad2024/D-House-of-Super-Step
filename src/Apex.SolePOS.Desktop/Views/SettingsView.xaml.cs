using System.Diagnostics;
using System.Windows.Input;
using Apex.SolePOS.Desktop.ViewModels;

namespace Apex.SolePOS.Desktop.Views;

public partial class SettingsView
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public SettingsView() => InitializeComponent();

    /// <summary>The scanner test box notes when each character arrives, to tell a scanner from typing.</summary>
    private void OnScannerTestText(object sender, TextCompositionEventArgs e)
    {
        if (DataContext is SettingsViewModel model)
        {
            foreach (var c in e.Text)
            {
                model.ScannerTestCharacter(c, _clock.Elapsed);
            }
        }
    }

    private void OnScannerTestKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return && DataContext is SettingsViewModel model)
        {
            e.Handled = true;
            model.ScannerTestEnter(_clock.Elapsed);
        }
    }
}
