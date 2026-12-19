using System.Windows;
using System.Windows.Controls;

namespace Apex.SolePOS.Desktop.Controls;

/// <summary>
/// Lets a <see cref="PasswordBox"/> take part in two-way data binding (PasswordBox.Password is not bindable).
/// Usage: <c>controls:PasswordHelper.Attach="True" controls:PasswordHelper.Password="{Binding Password}"</c>.
/// </summary>
public static class PasswordHelper
{
    public static readonly DependencyProperty PasswordProperty = DependencyProperty.RegisterAttached(
        "Password", typeof(string), typeof(PasswordHelper),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnPasswordChanged));

    public static readonly DependencyProperty AttachProperty = DependencyProperty.RegisterAttached(
        "Attach", typeof(bool), typeof(PasswordHelper), new PropertyMetadata(false, OnAttachChanged));

    private static readonly DependencyProperty IsUpdatingProperty = DependencyProperty.RegisterAttached(
        "IsUpdating", typeof(bool), typeof(PasswordHelper));

    public static string GetPassword(DependencyObject d) => (string)d.GetValue(PasswordProperty);

    public static void SetPassword(DependencyObject d, string value) => d.SetValue(PasswordProperty, value);

    public static bool GetAttach(DependencyObject d) => (bool)d.GetValue(AttachProperty);

    public static void SetAttach(DependencyObject d, bool value) => d.SetValue(AttachProperty, value);

    private static void OnAttachChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box)
        {
            return;
        }

        box.PasswordChanged -= OnPasswordBoxChanged;
        if ((bool)e.NewValue)
        {
            box.PasswordChanged += OnPasswordBoxChanged;
        }
    }

    private static void OnPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PasswordBox box && !(bool)box.GetValue(IsUpdatingProperty))
        {
            var value = e.NewValue as string ?? string.Empty;
            if (box.Password != value)
            {
                box.Password = value;
            }
        }
    }

    private static void OnPasswordBoxChanged(object sender, RoutedEventArgs e)
    {
        var box = (PasswordBox)sender;
        box.SetValue(IsUpdatingProperty, true);
        SetPassword(box, box.Password);
        box.SetValue(IsUpdatingProperty, false);
    }
}
