using System.Collections;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace Apex.SolePOS.Desktop.Controls;

/// <summary>
/// A drop-down list the user can type into: the list narrows to the items whose text contains what was typed
/// (not only the first letters). Enter or Tab picks the highlighted item; Escape restores the previous choice.
/// Bind <see cref="Selector.SelectedItem"/> as usual; set <see cref="ItemsControl.DisplayMemberPath"/> for objects.
/// </summary>
public sealed class SearchComboBox : ComboBox
{
    private ICollectionView? _view;
    private bool _updatingText;
    private object? _selectionBeforeFilter;
    private bool _filtering;

    static SearchComboBox()
    {
        IsEditableProperty.OverrideMetadata(typeof(SearchComboBox), new FrameworkPropertyMetadata(true));
        IsTextSearchEnabledProperty.OverrideMetadata(typeof(SearchComboBox), new FrameworkPropertyMetadata(false));
        StaysOpenOnEditProperty.OverrideMetadata(typeof(SearchComboBox), new FrameworkPropertyMetadata(true));
    }

    public SearchComboBox()
    {
        AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(OnTextChanged));
    }

    protected override void OnItemsSourceChanged(IEnumerable oldValue, IEnumerable newValue)
    {
        if (newValue is not null && !ReferenceEquals(newValue, _view))
        {
            // A private view, so filtering here never affects other controls bound to the same collection.
            // SetCurrentValue keeps the XAML binding: if the bound collection is replaced, it is wrapped again.
            _view = new CollectionViewSource { Source = newValue }.View;
            SetCurrentValue(ItemsSourceProperty, _view);
            return;
        }

        if (newValue is null)
        {
            _view = null;
        }

        base.OnItemsSourceChanged(oldValue, newValue);
    }

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        if (SelectedItem is not null && !IsDropDownOpen)
        {
            ClearFilter();
        }
    }

    protected override void OnDropDownClosed(EventArgs e)
    {
        base.OnDropDownClosed(e);
        RestoreSelectionText();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        switch (e.Key)
        {
            case Key.Enter or Key.Tab when IsDropDownOpen:
                var pick = SelectedItem ?? _view?.Cast<object>().FirstOrDefault();
                IsDropDownOpen = false;
                if (pick is not null)
                {
                    SelectedItem = pick;
                }

                RestoreSelectionText();
                e.Handled = e.Key == Key.Enter;
                break;
            case Key.Escape when IsDropDownOpen:
                SelectedItem = _selectionBeforeFilter ?? SelectedItem;
                IsDropDownOpen = false;
                RestoreSelectionText();
                e.Handled = true;
                break;
            case Key.Down when !IsDropDownOpen:
                IsDropDownOpen = true;
                break;
        }

        base.OnPreviewKeyDown(e);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        if (!IsKeyboardFocusWithin)
        {
            RestoreSelectionText();
        }
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingText || _view is null || !IsKeyboardFocusWithin)
        {
            return;
        }

        var typed = Text;
        var selectedText = SelectedItem is null ? null : GetItemText(SelectedItem);
        if (string.Equals(typed, selectedText, StringComparison.Ordinal))
        {
            return;
        }

        if (!_filtering)
        {
            _filtering = true;
            _selectionBeforeFilter = SelectedItem;
        }

        _view.Filter = string.IsNullOrWhiteSpace(typed)
            ? null
            : item => GetItemText(item).Contains(typed.Trim(), StringComparison.CurrentCultureIgnoreCase);
        IsDropDownOpen = true;

        // Keep what the user typed (the filter may have cleared the selection, which would replace the text).
        if (!string.Equals(Text, typed, StringComparison.Ordinal))
        {
            SetTextKeepingCaret(typed);
        }
    }

    private void RestoreSelectionText()
    {
        if (_filtering && SelectedItem is null && _selectionBeforeFilter is not null)
        {
            // Nothing was picked: keep the previous choice rather than leaving the field empty.
            SelectedItem = _selectionBeforeFilter;
        }

        _filtering = false;
        _selectionBeforeFilter = null;
        ClearFilter();
        SetTextKeepingCaret(SelectedItem is null ? string.Empty : GetItemText(SelectedItem));
    }

    private void ClearFilter()
    {
        if (_view?.Filter is not null)
        {
            _view.Filter = null;
        }
    }

    private void SetTextKeepingCaret(string text)
    {
        _updatingText = true;
        try
        {
            Text = text;
            if (GetTemplateChild("PART_EditableTextBox") is TextBox box)
            {
                box.CaretIndex = text.Length;
            }
        }
        finally
        {
            _updatingText = false;
        }
    }

    private string GetItemText(object item)
    {
        if (string.IsNullOrEmpty(DisplayMemberPath))
        {
            return item.ToString() ?? string.Empty;
        }

        var property = TypeDescriptor.GetProperties(item)[DisplayMemberPath];
        return property?.GetValue(item)?.ToString() ?? string.Empty;
    }
}
