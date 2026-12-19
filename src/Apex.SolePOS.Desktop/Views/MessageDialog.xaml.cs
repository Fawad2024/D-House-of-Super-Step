using System.Windows;
using Apex.SolePOS.Desktop.Controls;

namespace Apex.SolePOS.Desktop.Views;

public enum MessageKind
{
    Information,
    Success,
    Warning,
    Error,
    Question,
}

/// <summary>
/// The application's own message box: branded, readable in both themes, keyboard friendly (Enter = main action,
/// Esc = cancel). For destructive confirmations the safe choice has keyboard focus, so Enter does not destroy anything.
/// </summary>
public partial class MessageDialog
{
    public MessageDialog(MessageKind kind, string heading, string message, string primaryText, string? secondaryText, bool destructive)
    {
        InitializeComponent();
        Title = heading;
        HeadingText.Text = heading;
        MessageText.Text = message;
        PrimaryButton.Content = primaryText;
        if (secondaryText is null)
        {
            SecondaryButton.Visibility = Visibility.Collapsed;
            PrimaryButton.IsCancel = true;
            PrimaryButton.Margin = new Thickness(0);
        }
        else
        {
            SecondaryButton.Content = secondaryText;
        }

        var (glyph, foreground, background) = kind switch
        {
            MessageKind.Success => (Icons.CheckMark, "Status.SuccessText", "Status.SuccessSubtle"),
            MessageKind.Warning => (Icons.Warning, "Status.WarningText", "Status.WarningSubtle"),
            MessageKind.Error => (Icons.Error, "Status.ErrorText", "Status.ErrorSubtle"),
            MessageKind.Question => (Icons.Help, "Brand.PrimaryText", "Status.InfoSubtle"),
            _ => (Icons.Info, "Brand.PrimaryText", "Status.InfoSubtle"),
        };
        IconGlyph.Text = glyph;
        IconGlyph.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, foreground);
        IconPlate.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, background);

        if (destructive)
        {
            PrimaryButton.Style = (Style)FindResource("DangerFilledButton");
            PrimaryButton.IsDefault = false;
            SecondaryButton.IsDefault = true;
            Loaded += (_, _) => SecondaryButton.Focus();
        }
        else
        {
            Loaded += (_, _) => PrimaryButton.Focus();
        }
    }

    private void OnPrimary(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnSecondary(object sender, RoutedEventArgs e) => DialogResult = false;
}
