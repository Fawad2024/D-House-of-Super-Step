using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Apex.SolePOS.Application.Navigation;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Desktop.ViewModels;
using Apex.SolePOS.Desktop.Views;
using Apex.SolePOS.Domain.Identity;
using static Apex.SolePOS.DesktopTests.Shop;

namespace Apex.SolePOS.DesktopTests;

/// <summary>Draws every page and every tab in the real main window (outside the visible screen) and finds fields that show nothing because of a wrong name.</summary>
public sealed class ScreenTests
{
    private sealed class BindingErrors : TraceListener
    {
        public List<string> Found { get; } = [];

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
            if (message is not null)
            {
                Found.Add(message);
            }
        }
    }

    [Theory]
    [InlineData(UiTheme.Light, Owner)]
    [InlineData(UiTheme.Dark, Owner)]
    [InlineData(UiTheme.Light, Cashier)]
    public Task Every_page_and_tab_is_drawn_without_errors(UiTheme theme, string user) => Shop.Run(async shop =>
    {
        PresentationTraceSources.Refresh();
        var errors = new BindingErrors();
        PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        var main = shop.Get<MainViewModel>();
        var window = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, WindowState = WindowState.Normal, Left = -20_000, Top = 0, Width = 1366, Height = 768, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            shop.Get<ThemeService>().Apply(theme);
            await main.InitializeAsync();
            if (main.Mode != NavigationMode.Advanced)
            {
                await Press(main, main.ToggleModeCommand);
            }

            window.DataContext = main;
            window.Show();
            var (pages, tabs) = (0, 0);
            foreach (var item in main.NavItems.Where(i => i.IsAvailable).ToList())
            {
                await Press(main, main.OpenModuleCommand, item.Key);
                await Draw(window);
                pages++;
                foreach (var tab in All<TabControl>(window).ToList())
                {
                    for (var i = 0; i < tab.Items.Count; i++)
                    {
                        if (tab.Items[i] is TabItem { Visibility: not Visibility.Visible })
                        {
                            continue;
                        }

                        tab.SelectedIndex = i;
                        await Draw(window);
                        tabs++;
                    }
                }

                Assert.True(main.CurrentPage!.ErrorMessage is null, $"{item.Title}: {main.CurrentPage.ErrorMessage}");
                Assert.True(errors.Found.Count == 0, $"{item.Title}: {string.Join("\n", errors.Found.Distinct().Take(10))}");
            }

            await Press(main, main.LockScreenCommand);
            await Draw(window);
            Assert.All(All<Button>(window).Where(b => b.IsVisible && b.IsEnabled), b => Assert.Contains(b.Command, new[] { main.UnlockCommand, main.ToggleUnlockMethodCommand, main.SignOutFromLockCommand }));
            Assert.True(user == Cashier ? pages >= 3 : pages >= 15 && tabs >= 25, $"Only {pages} pages and {tabs} tabs were drawn.");
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(errors);
            window.DataContext = null;
            window.Close();
            shop.Get<ThemeService>().Apply(UiTheme.Light);
        }
    }, user);

    private static async Task Draw(Window window)
    {
        await Ui.Settle();
        window.UpdateLayout();
        await Ui.Settle();
    }

    private static IEnumerable<T> All<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found)
            {
                yield return found;
            }

            foreach (var inner in All<T>(child))
            {
                yield return inner;
            }
        }
    }
}
