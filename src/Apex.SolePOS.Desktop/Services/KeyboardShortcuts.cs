namespace Apex.SolePOS.Desktop.Services;

public sealed record KeyboardShortcut(string Keys, string Action);

/// <summary>Keyboard shortcuts of the main window (bound in MainWindow.xaml; listed on the Help page).</summary>
public static class KeyboardShortcuts
{
    public static IReadOnlyList<KeyboardShortcut> All { get; } =
    [
        new("Ctrl+1 … Ctrl+9", "Open the 1st … 9th item of the menu"),
        new("Ctrl+F", "Go to the search box of the current page"),
        new("F3", "Find an article (opens Products with the search box ready)"),
        new("F5", "Refresh the current page"),
        new("F1", "Help and Support"),
        new("Ctrl+Shift+M", "Switch between the simple and the advanced menu"),
        new("Ctrl+Shift+T", "Switch between the light and the dark theme"),
        new("Ctrl+Shift+P", "Change your password"),
        new("Ctrl+L", "Lock the screen (your open work stays; unlock with your password or PIN)"),
        new("Ctrl+Shift+L", "Sign out"),
        new("F2", "New Sale: go to the article number box"),
        new("F3 (New Sale)", "Choose the customer"),
        new("F4", "New Sale: discount on an item or the whole bill"),
        new("F5 (New Sale)", "Hold the bill"),
        new("F6", "New Sale: held bills (resume or throw away)"),
        new("F7", "New Sale: price check"),
        new("F8", "New Sale: payment (cash received, or the split payment)"),
        new("F9", "New Sale: print the last receipt again"),
        new("F10", "New Sale: complete the sale"),
        new("Enter", "Confirm the main action of a form or dialog"),
        new("Esc", "Close a dialog or drop-down list without changes"),
        new("Tab / Shift+Tab", "Move to the next / previous field"),
    ];
}
