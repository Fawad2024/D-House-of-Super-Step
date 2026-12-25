using System.Reflection;
using System.Runtime.CompilerServices;
using Apex.SolePOS.Desktop;
using Apex.SolePOS.Desktop.ViewModels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.DesktopTests;

public sealed class CompletenessTests
{
    /// <summary>Every button's command belongs to a test file "[screen]Tests.cs" that presses it. A new button without a test fails here.</summary>
    [Fact]
    public void Every_button_of_every_screen_is_pressed_by_a_test()
    {
        var folder = Path.GetDirectoryName(ThisFile())!;
        List<string> missing = [];
        foreach (var screen in typeof(App).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(ObservableObject))).OrderBy(t => t.Name))
        {
            var buttons = screen.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.PropertyType.IsAssignableTo(typeof(IRelayCommand)) && p.DeclaringType == screen).Select(p => p.Name).ToList();
            if (buttons.Count == 0)
            {
                continue;
            }

            // A row or part of a screen is tested with its screen, so it may be in any test file.
            var file = Path.Combine(folder, screen.Name + "Tests.cs");
            var tests = File.Exists(file) ? File.ReadAllText(file)
                : screen.IsSubclassOf(typeof(ViewModelBase)) && !screen.IsAbstract ? string.Empty
                : string.Join("\n", Directory.EnumerateFiles(folder, "*.cs").Select(File.ReadAllText));
            var untested = buttons.Where(b => !tests.Contains("." + b, StringComparison.Ordinal)).ToList();
            if (untested.Count > 0)
            {
                missing.Add($"{screen.Name}: {string.Join(", ", untested)}");
            }
        }

        Assert.True(missing.Count == 0, "Buttons without a test:\n" + string.Join("\n", missing));
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;
}
