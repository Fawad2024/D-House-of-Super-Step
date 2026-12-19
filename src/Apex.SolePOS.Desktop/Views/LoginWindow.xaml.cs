using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Apex.SolePOS.Desktop.ViewModels;

namespace Apex.SolePOS.Desktop.Views;

public partial class LoginWindow
{
    public LoginWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is LoginViewModel old)
            {
                old.FocusRequested -= OnFocusRequested;
            }

            if (e.NewValue is LoginViewModel vm)
            {
                vm.FocusRequested += OnFocusRequested;
            }
        };
    }

    /// <summary>Puts the cursor in the field the view model asks for (after the panel switch has been drawn).</summary>
    private void OnFocusRequested(object? sender, string elementName) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            var target = FindName(elementName) as Control;
            if (elementName == nameof(PasswordInput) && PasswordVisibleBox.IsVisible)
            {
                target = PasswordVisibleBox;
            }

            if (target is { IsVisible: true })
            {
                target.Focus();
                if (target is TextBox box)
                {
                    box.SelectAll();
                }
            }
        });

    /// <summary>Keeps the cursor in the password field when it is shown or hidden.</summary>
    private void OnShowPasswordClick(object sender, RoutedEventArgs e) => OnFocusRequested(this, nameof(PasswordInput));

    /// <summary>A PIN has digits only.</summary>
    private void OnPinTextInput(object sender, TextCompositionEventArgs e) => e.Handled = !e.Text.All(char.IsAsciiDigit);

    /// <summary>Warns when Caps Lock is on while typing the password (a common cause of failed sign-ins).</summary>
    private void OnPasswordKey(object sender, RoutedEventArgs e) =>
        CapsLockWarning.Visibility = Keyboard.IsKeyToggled(Key.CapsLock) ? Visibility.Visible : Visibility.Collapsed;
}
