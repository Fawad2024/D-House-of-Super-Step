using System.Windows.Input;
using System.Windows.Threading;
using Apex.SolePOS.Desktop.Controls;
using Apex.SolePOS.Desktop.ViewModels;

namespace Apex.SolePOS.Desktop.Views;

public partial class MainWindow
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel old)
            {
                old.UnlockFocusRequested -= OnUnlockFocusRequested;
                old.SearchFocusRequested -= OnSearchFocusRequested;
            }

            if (e.NewValue is MainViewModel vm)
            {
                vm.UnlockFocusRequested += OnUnlockFocusRequested;
                vm.SearchFocusRequested += OnSearchFocusRequested;
            }
        };

        // Any key press, click or mouse movement in the window counts as use; the screen locks after a quiet period.
        PreviewKeyDown += (_, _) => (DataContext as MainViewModel)?.NoteUserActivity();
        PreviewMouseDown += (_, _) => (DataContext as MainViewModel)?.NoteUserActivity();
        PreviewMouseMove += (_, _) => (DataContext as MainViewModel)?.NoteUserActivity();
        PreviewMouseWheel += (_, _) => (DataContext as MainViewModel)?.NoteUserActivity();
    }

    /// <summary>F3: the Products page was opened for a search; focus its search box once it is shown.</summary>
    private void OnSearchFocusRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Ui.FocusPrimarySearch(PageHost));

    /// <summary>Ctrl+F: go to the current page's search box.</summary>
    private void OnFind(object sender, ExecutedRoutedEventArgs e) => Ui.FocusPrimarySearch(PageHost);

    private void OnUnlockFocusRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            UnlockSecretBox.Focus();
            Keyboard.Focus(UnlockSecretBox);
        });
}
