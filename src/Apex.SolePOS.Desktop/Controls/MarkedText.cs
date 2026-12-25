using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace Apex.SolePOS.Desktop.Controls;

/// <summary>Text for a TextBlock in which the parts between ** and ** (names of buttons and fields) are shown bold.</summary>
public static class MarkedText
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.RegisterAttached("Text", typeof(string), typeof(MarkedText), new PropertyMetadata(null, OnTextChanged));

    public static string? GetText(DependencyObject element) => (string?)element?.GetValue(TextProperty);

    public static void SetText(DependencyObject element, string? value) => element?.SetValue(TextProperty, value);

    private static void OnTextChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBlock block)
        {
            return;
        }

        block.Inlines.Clear();
        var parts = ((string?)e.NewValue ?? string.Empty).Split("**");
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length > 0)
            {
                block.Inlines.Add(new Run(parts[i]) { FontWeight = i % 2 == 1 ? FontWeights.SemiBold : FontWeights.Normal });
            }
        }
    }
}
