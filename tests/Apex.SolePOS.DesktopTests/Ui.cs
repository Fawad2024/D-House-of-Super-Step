using System.Reflection;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Apex.SolePOS.Desktop;
using Apex.SolePOS.Desktop.Controls;
using Apex.SolePOS.Desktop.Services;
using Serilog;
using Serilog.Core;
using Serilog.Events;

[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)] // one Windows screen thread, as in the program

namespace Apex.SolePOS.DesktopTests;

/// <summary>
/// The screen thread of the tests, with the program's real colours and styles. The program's own <see cref="App"/> is never
/// started: it would open the shop's real data folder.
/// </summary>
internal static class Ui
{
    private static readonly Lazy<Dispatcher> Screen = new(Start);

    /// <summary>Errors nobody expected: written to the log as errors, or thrown on the screen thread.</summary>
    public static List<string> Problems { get; } = [];

    public static async Task Run(Func<Task> test)
    {
        await await Screen.Value.InvokeAsync(test).Task.WaitAsync(TimeSpan.FromMinutes(3));
    }

    /// <summary>Lets everything that was started on the screen thread finish.</summary>
    public static async Task Settle()
    {
        for (var i = 0; i < 3; i++)
        {
            await Task.Delay(1);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
    }

    private static Dispatcher Start()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            try
            {
                UseProgramResources();
                UiLanguage.ApplyCulture();
                Log.Logger = new LoggerConfiguration().MinimumLevel.Warning().WriteTo.Sink(new ProblemSink()).CreateLogger();
                Dispatcher.CurrentDispatcher.UnhandledException += (_, e) =>
                {
                    Problems.Add(e.Exception.ToString());
                    e.Handled = true;
                };
                Outside.StandIn();
                ready.SetResult(Dispatcher.CurrentDispatcher);
            }
            catch (Exception ex)
            {
                ready.SetException(ex);
                return;
            }

            Dispatcher.Run();
        })
        { IsBackground = true, Name = "Screen" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }

    /// <summary>The same dictionaries and converters as App.xaml (a missing one makes the page tests fail).</summary>
    private static void UseProgramResources()
    {
        // "pack://application:,,,/Assets/…" is looked for in the program's own file, not in the test's.
        var test = Assembly.GetEntryAssembly();
        Assembly.SetEntryAssembly(typeof(App).Assembly);
        _ = System.Windows.Application.ResourceAssembly;
        Assembly.SetEntryAssembly(test);

        var resources = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }.Resources;
        foreach (var theme in new[] { "Colors.Light", "Controls" })
        {
            resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/ApexSolePOS;component/Themes/{theme}.xaml") });
        }

        resources["TextToVisibility"] = new TextToVisibilityConverter();
        resources["InverseBoolToVisibility"] = new InverseBoolToVisibilityConverter();
        resources["InverseBool"] = new InverseBoolConverter();
        resources["ZeroToVisibility"] = new ZeroToVisibilityConverter();
        resources["AllTrueToVisibility"] = new AllTrueToVisibilityConverter();
        resources["NullToCollapsed"] = new NullToCollapsedConverter();
        resources["NonZero"] = new NonZeroConverter();
        resources["EqualsToVisibility"] = new EqualsToVisibilityConverter();
        resources["EqualsConverter"] = new EqualsConverter();
        resources["BrandLogoDescription"] = "Shop logo";
        resources[LogoResources.OfficialLogoKey] = new BitmapImage(new Uri("pack://application:,,,/ApexSolePOS;component/Assets/brand-logo.jpg"));
        LogoResources.Apply(null);
    }

    private sealed class ProblemSink : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            if (logEvent.Level >= LogEventLevel.Error)
            {
                lock (Problems)
                {
                    Problems.Add(logEvent.RenderMessage() + " " + logEvent.Exception);
                }
            }
        }
    }
}
