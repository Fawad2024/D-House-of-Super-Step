using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Apex.SolePOS.Desktop.Controls;

/// <summary>Attached properties used by the shared styles in Themes/Controls.xaml.</summary>
public static class Ui
{
    /// <summary>An icon (see <see cref="Icons"/>) shown before a button's text.</summary>
    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.RegisterAttached("Glyph", typeof(string), typeof(Ui), new FrameworkPropertyMetadata(null));

    /// <summary>Grey example text shown inside an empty text box or combo box.</summary>
    public static readonly DependencyProperty PlaceholderProperty =
        DependencyProperty.RegisterAttached("Placeholder", typeof(string), typeof(Ui), new FrameworkPropertyMetadata(null));

    /// <summary>Help text shown under a form field (FormField style).</summary>
    public static readonly DependencyProperty HintProperty =
        DependencyProperty.RegisterAttached("Hint", typeof(string), typeof(Ui), new FrameworkPropertyMetadata(null));

    /// <summary>
    /// Marks a page's main search box: it receives keyboard focus when the page opens, and Ctrl+F returns to it.
    /// </summary>
    public static readonly DependencyProperty IsPrimarySearchProperty =
        DependencyProperty.RegisterAttached("IsPrimarySearch", typeof(bool), typeof(Ui), new PropertyMetadata(false, OnFocusRequestChanged));

    /// <summary>Gives the element keyboard focus when it is first shown.</summary>
    public static readonly DependencyProperty FocusOnLoadProperty =
        DependencyProperty.RegisterAttached("FocusOnLoad", typeof(bool), typeof(Ui), new PropertyMetadata(false, OnFocusRequestChanged));

    /// <summary>
    /// Selects the whole text when the box gets focus (by click or Tab), so typing a quantity replaces the one shown
    /// instead of adding digits to it.
    /// </summary>
    public static readonly DependencyProperty SelectAllOnFocusProperty =
        DependencyProperty.RegisterAttached("SelectAllOnFocus", typeof(bool), typeof(Ui), new PropertyMetadata(false, OnSelectAllOnFocusChanged));

    public static bool GetSelectAllOnFocus(DependencyObject d) => (bool)d.GetValue(SelectAllOnFocusProperty);
    public static void SetSelectAllOnFocus(DependencyObject d, bool value) => d.SetValue(SelectAllOnFocusProperty, value);

    private static void OnSelectAllOnFocusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box)
        {
            return;
        }

        box.GotKeyboardFocus -= SelectAllOnGotFocus;
        box.PreviewMouseLeftButtonDown -= FocusWithoutPlacingCaret;
        if (e.NewValue is true)
        {
            box.GotKeyboardFocus += SelectAllOnGotFocus;
            box.PreviewMouseLeftButtonDown += FocusWithoutPlacingCaret;
        }
    }

    private static void SelectAllOnGotFocus(object sender, KeyboardFocusChangedEventArgs e) => ((TextBox)sender).SelectAll();

    private static void FocusWithoutPlacingCaret(object sender, MouseButtonEventArgs e)
    {
        // The first click only focuses (and so selects all); a click in a focused box places the caret as usual.
        if (sender is TextBox { IsKeyboardFocusWithin: false } box)
        {
            box.Focus();
            e.Handled = true;
        }
    }

    public static string? GetGlyph(DependencyObject d) => (string?)d.GetValue(GlyphProperty);
    public static void SetGlyph(DependencyObject d, string? value) => d.SetValue(GlyphProperty, value);
    public static string? GetPlaceholder(DependencyObject d) => (string?)d.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject d, string? value) => d.SetValue(PlaceholderProperty, value);
    public static string? GetHint(DependencyObject d) => (string?)d.GetValue(HintProperty);
    public static void SetHint(DependencyObject d, string? value) => d.SetValue(HintProperty, value);
    public static bool GetIsPrimarySearch(DependencyObject d) => (bool)d.GetValue(IsPrimarySearchProperty);
    public static void SetIsPrimarySearch(DependencyObject d, bool value) => d.SetValue(IsPrimarySearchProperty, value);
    public static bool GetFocusOnLoad(DependencyObject d) => (bool)d.GetValue(FocusOnLoadProperty);
    public static void SetFocusOnLoad(DependencyObject d, bool value) => d.SetValue(FocusOnLoadProperty, value);

    /// <summary>Moves keyboard focus to the primary search box inside <paramref name="root"/>, if there is one.</summary>
    public static bool FocusPrimarySearch(DependencyObject root)
    {
        if (FindPrimarySearch(root) is not { } element)
        {
            return false;
        }

        element.Focus();
        if (element is TextBox box)
        {
            box.SelectAll();
        }

        return true;
    }

    private static UIElement? FindPrimarySearch(DependencyObject root)
    {
        if (root is UIElement { IsVisible: true } candidate && GetIsPrimarySearch(root))
        {
            return candidate;
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (FindPrimarySearch(VisualTreeHelper.GetChild(root, i)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static void OnFocusRequestChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || e.NewValue is not true)
        {
            return;
        }

        if (element.IsLoaded)
        {
            FocusLater(element);
        }
        else
        {
            element.Loaded += OnLoaded;
        }

        // A page that switches between panels (list, form, details) loads them all at once, hidden: the element also
        // takes focus each time its panel is shown.
        element.IsVisibleChanged -= OnVisibleChanged;
        element.IsVisibleChanged += OnVisibleChanged;
    }

    private static void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is FrameworkElement { IsLoaded: true } element && (GetFocusOnLoad(element) || GetIsPrimarySearch(element)))
        {
            FocusLater(element);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        element.Loaded -= OnLoaded;
        FocusLater(element);
    }

    private static void FocusLater(FrameworkElement element) =>
        element.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            // Someone moving through the menu with the arrow keys keeps focus in the menu; otherwise (mouse click,
            // shortcut, first page) the search box gets focus so typing can start immediately.
            var browsingMenuWithKeyboard = Keyboard.FocusedElement is ListBoxItem &&
                                           InputManager.Current.MostRecentInputDevice is KeyboardDevice;
            if (element.IsVisible && element.Focusable && !browsingMenuWithKeyboard)
            {
                element.Focus();
                // A prefilled field (e.g. the suggested business name) is selected, so typing replaces it.
                if (element is TextBox box)
                {
                    box.SelectAll();
                }
            }
        });

    /// <summary>
    /// Keeps the columns of a data grid readable on a narrow screen: cut-off text ends with "…", and columns keep their
    /// width, so the grid scrolls sideways instead of squeezing them.
    /// </summary>
    public static readonly DependencyProperty ReadableColumnsProperty = DependencyProperty.RegisterAttached(
        "ReadableColumns", typeof(bool), typeof(Ui), new PropertyMetadata(false, OnReadableColumnsChanged));

    /// <summary>The least width of a column that shares the free space.</summary>
    private const double SharedColumnMinimum = 90;

    private static readonly Style TrimmedText = CreateTrimmedText();

    public static bool GetReadableColumns(DependencyObject element) => (bool)element.GetValue(ReadableColumnsProperty);

    public static void SetReadableColumns(DependencyObject element, bool value) => element.SetValue(ReadableColumnsProperty, value);

    private static Style CreateTrimmedText()
    {
        var style = new Style(typeof(TextBlock), DataGridTextColumn.DefaultElementStyle);
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        style.Seal();
        return style;
    }

    private static void OnReadableColumnsChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not DataGrid grid || e.NewValue is not true)
        {
            return;
        }

        KeepReadable(grid.Columns);
        grid.Columns.CollectionChanged += (_, change) => KeepReadable(change.NewItems?.OfType<DataGridColumn>() ?? []);
    }

    private static void KeepReadable(IEnumerable<DataGridColumn> columns)
    {
        foreach (var column in columns)
        {
            if (column is DataGridTextColumn text && ReferenceEquals(text.ElementStyle, DataGridTextColumn.DefaultElementStyle))
            {
                text.ElementStyle = TrimmedText;
            }

            if (column.ReadLocalValue(DataGridColumn.MinWidthProperty) == DependencyProperty.UnsetValue && !column.Width.IsAuto)
            {
                column.MinWidth = Math.Min(column.Width.IsAbsolute ? column.Width.Value : SharedColumnMinimum, column.MaxWidth);
            }
        }
    }
}
