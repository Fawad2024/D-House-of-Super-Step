using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Diagnostics;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Apex.SolePOS.Application.Hardware;
using Apex.SolePOS.Desktop.ViewModels;

namespace Apex.SolePOS.Desktop.Views;

/// <summary>
/// The till. Function keys work wherever the focus is on the page (F2 article, F3 customer, F4 discount, F5 hold,
/// F6 held bills, F7 price check, F8 payment, F9 reprint, F10 complete; Esc closes the open panel). They are handled
/// here before the main window sees them, so on this page F3 and F5 do the till's work.
/// </summary>
public partial class PointOfSaleView : UserControl
{
    private readonly ScanDetector _scanner = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private PointOfSaleViewModel? _model;

    public PointOfSaleView()
    {
        InitializeComponent();
        PreviewTextInput += OnPreviewTextInput;
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => FocusTarget("article");
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_model is not null)
        {
            _model.FocusRequested -= OnFocusRequested;
        }

        _model = e.NewValue as PointOfSaleViewModel;
        if (_model is not null)
        {
            _model.FocusRequested += OnFocusRequested;
        }
    }

    private void OnFocusRequested(object? sender, string target) =>
        // After the bindings have updated (a panel shown, a list filled), so the element is visible.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => FocusTarget(target));

    private void FocusTarget(string target)
    {
        if (_model is null || !IsVisible)
        {
            return;
        }

        UIElement? element = target switch
        {
            "article" => ArticleBox,
            "quantity" => QuantityBox,
            "sizes" => SizesList.SelectedItem is not null ? SizesList : _model.SelectedColour is null ? ColoursList : SizesList,
            "received" => _model.IsCash ? ReceivedBox : _model.NeedsGiftCard ? GiftCardBox : _model.NeedsReference ? ReferenceBox : MethodsList,
            "reference" => _model.NeedsGiftCard ? GiftCardBox : _model.NeedsReference ? ReferenceBox : MethodsList,
            "panel" => _model.Panel switch
            {
                TillPanel.Matches => MatchesList,
                TillPanel.Customer => CustomerSearchBox,
                TillPanel.Discount => LineDiscountBox,
                TillPanel.Payment => PartMethodBox,
                TillPanel.Hold => HoldLabelBox,
                TillPanel.Resume => HeldList,
                TillPanel.PriceCheck => PriceCheckBox,
                TillPanel.Approval => ManagerUserBox,
                TillPanel.Share => SharePanel.SaveButton,
                _ => ArticleBox,
            },
            _ => null,
        };
        if (element is null)
        {
            return;
        }

        if (target == "sizes")
        {
            SizesList.BringIntoView(); // on a small screen they can be below the visible part
        }

        if (element is ListBox { SelectedItem: { } selected } list && list.ItemContainerGenerator.ContainerFromItem(selected) is ListBoxItem item)
        {
            item.Focus();
            return;
        }

        element.Focus();
        Keyboard.Focus(element);
        if (element is TextBox box)
        {
            box.SelectAll();
        }
    }

    /// <summary>On a narrow screen "Complete sale" gets a row of its own, so its text is never cut.</summary>
    private void OnBillButtonsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 480;
        Grid.SetRow(CompleteButton, narrow ? 1 : 0);
        Grid.SetColumn(CompleteButton, narrow ? 0 : 2);
        Grid.SetColumnSpan(CompleteButton, narrow ? 3 : 1);
        CompleteButton.Margin = new Thickness(0, narrow ? 6 : 0, 0, 0);
    }

    /// <summary>
    /// With the barcode scanner switched on, characters typed while the focus is not in a text box are collected; a
    /// fast burst ending with Enter is a scan and is looked up as an article (see <see cref="ScanDetector"/>).
    /// Typing into a text box is never touched, and with the scanner off nothing here runs.
    /// </summary>
    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (_model is not { ScannerOn: true } || IsTextInput(e.OriginalSource) || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        foreach (var c in e.Text)
        {
            if (!char.IsControl(c))
            {
                _scanner.Push(c, _clock.Elapsed);
            }
        }

        e.Handled = true;
    }

    private static bool IsTextInput(object source) =>
        source is TextBoxBase or PasswordBox || (source is DependencyObject d && FindParent<TextBoxBase>(d) is not null);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_model is null)
        {
            return;
        }

        if (e.Key == Key.Return && _model.ScannerOn && !IsTextInput(e.OriginalSource) && _scanner.Length > 0)
        {
            if (_scanner.Enter(_clock.Elapsed) is { } scan)
            {
                e.Handled = true;
                _model.Scanned(scan.Code);
            }

            return;
        }

        // F10 arrives as a system key (it would otherwise open the window menu).
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers != ModifierKeys.None && key != Key.Escape)
        {
            return;
        }

        ICommand? command = key switch
        {
            Key.F2 => _model.FocusArticleCommand,
            Key.F3 => _model.OpenCustomerCommand,
            Key.F4 => _model.OpenDiscountCommand,
            Key.F5 => _model.OpenHoldCommand,
            Key.F6 => _model.OpenResumeCommand,
            Key.F7 => _model.OpenPriceCheckCommand,
            Key.F8 => _model.IsSplit || _model.Panel == TillPanel.Payment ? _model.OpenSplitCommand : _model.FocusPaymentCommand,
            Key.F9 => _model.PrintLastCommand,
            Key.F10 => _model.CompleteCommand,
            _ => null,
        };

        if (key == Key.Escape)
        {
            // A drop-down list closes first; then the open panel.
            if (e.OriginalSource is DependencyObject source && FindParent<ComboBox>(source) is { IsDropDownOpen: true })
            {
                return;
            }

            e.Handled = _model.CloseOpenPanel();
            return;
        }

        if (command is null)
        {
            return;
        }

        e.Handled = true;
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    private void OnSizesKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return)
        {
            e.Handled = true;
            FocusTarget("quantity");
        }
    }

    private void OnMatchDoubleClick(object sender, MouseButtonEventArgs e) => _model?.ChooseMatchCommand.Execute(null);

    private void OnCustomerDoubleClick(object sender, MouseButtonEventArgs e) => _model?.ChooseCustomerCommand.Execute(null);

    private void OnHeldDoubleClick(object sender, MouseButtonEventArgs e) => _model?.ResumeHeldCommand.Execute(null);

    private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        for (var current = child; current is not null; current = System.Windows.Media.VisualTreeHelper.GetParent(current))
        {
            if (current is T match)
            {
                return match;
            }

            if (current is not System.Windows.Media.Visual)
            {
                break;
            }
        }

        return null;
    }
}
