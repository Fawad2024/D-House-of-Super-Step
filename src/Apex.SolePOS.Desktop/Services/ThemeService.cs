using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Apex.SolePOS.Domain.Identity;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// Switches between the light (default) and dark colour dictionaries while the application runs, and asks Windows to
/// draw matching title bars. Styles reference colours with DynamicResource, so every open window updates at once.
/// </summary>
public sealed class ThemeService
{
    private const string ColorsPathMarker = "Themes/Colors.";

    public UiTheme Current { get; private set; } = UiTheme.Light;

    public void Apply(UiTheme theme)
    {
        var app = System.Windows.Application.Current;
        if (app is null)
        {
            return;
        }

        var dictionaries = app.Resources.MergedDictionaries;
        var replacement = new ResourceDictionary { Source = new Uri($"/{ColorsPathMarker}{theme}.xaml", UriKind.Relative) };
        var index = -1;
        for (var i = 0; i < dictionaries.Count; i++)
        {
            if (dictionaries[i].Source?.OriginalString.Contains(ColorsPathMarker, StringComparison.Ordinal) == true)
            {
                index = i;
                break;
            }
        }

        if (index >= 0)
        {
            dictionaries[index] = replacement;
        }
        else
        {
            dictionaries.Insert(0, replacement);
        }

        Current = theme;
        foreach (Window window in app.Windows)
        {
            ApplyTitleBar(window);
        }
    }

    /// <summary>Dark title bar in the dark theme (Windows 10 20H1 and later; ignored elsewhere).</summary>
    public void ApplyTitleBar(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            window.SourceInitialized -= OnSourceInitialized;
            window.SourceInitialized += OnSourceInitialized;
            return;
        }

        var useDark = Current == UiTheme.Dark ? 1 : 0;
        _ = NativeMethods.DwmSetWindowAttribute(handle, NativeMethods.DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            window.SourceInitialized -= OnSourceInitialized;
            ApplyTitleBar(window);
        }
    }

    private static class NativeMethods
    {
        public const int DwmwaUseImmersiveDarkMode = 20;

        [DllImport("dwmapi.dll", PreserveSig = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
