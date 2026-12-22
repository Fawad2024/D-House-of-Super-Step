using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Views;
using Apex.SolePOS.Hardware.Displays;
using CommunityToolkit.Mvvm.ComponentModel;
using Serilog;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>What the customer display window binds to.</summary>
public sealed partial class CustomerDisplayModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWelcome), nameof(IsItem), nameof(IsThanks), nameof(HasChange), nameof(Urdu), nameof(UrduWelcome), nameof(UrduThanks),
        nameof(TotalLabel), nameof(AmountLabel), nameof(PaidLabel), nameof(ChangeLabel))]
    private CustomerDisplayState _state = CustomerDisplayText.Idle(null);

    /// <summary>With Urdu on, the display shows Urdu wording beside or under the English (amounts stay in English digits).</summary>
    public bool Urdu => UiLanguage.Current.IsUrdu;

    public string? UrduWelcome => Urdu ? Application.Localization.UrduText.Find("Welcome") : null;
    public string? UrduThanks => Urdu ? Application.Localization.UrduText.Find("Thank you for shopping!") : null;
    public string TotalLabel => Label("Total");
    public string AmountLabel => Label("Amount");
    public string PaidLabel => Label("Paid");
    public string ChangeLabel => Label("Change");

    private string Label(string english) => Urdu ? Application.Localization.UrduText.Both(english) : english;

    public bool IsWelcome => State.Stage == CustomerDisplayStage.Welcome;
    public bool IsItem => State.Stage == CustomerDisplayStage.Item;
    public bool IsThanks => State.Stage == CustomerDisplayStage.Thanks;
    public bool HasChange => State.Change is not null;
}

/// <summary>
/// The optional customer display on a second screen. Off unless switched on in Settings › Devices; with no second
/// screen, or if anything goes wrong with it, it simply stays dark and the till carries on: it never throws.
/// </summary>
public sealed class CustomerDisplay
{
    /// <summary>How long the thank-you stays before the welcome screen comes back (a new item replaces it at once).</summary>
    public static readonly TimeSpan ThanksTime = TimeSpan.FromSeconds(20);

    private readonly CustomerDisplayModel _model = new();
    private HardwareSettings _settings = HardwareSettings.None;
    private string? _shop;
    private CustomerDisplayWindow? _window;
    private DispatcherTimer? _timer;
    private bool _failed;
    private bool _noScreenLogged;
    private bool _noScreen;

    public CustomerDisplay(Application.Security.CurrentSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        // Signing out closes the display (the next person's till switches it on again).
        session.Changed += (_, _) =>
        {
            if (session.CurrentUser is null)
            {
                System.Windows.Application.Current?.Dispatcher.Invoke(() => Configure(HardwareSettings.None, null));
            }
        };
    }

    /// <summary>True while the display is switched on and has not failed in this session.</summary>
    public bool IsOn => _settings.CustomerDisplay && !_failed;

    /// <summary>What is on the display now (also when it is off: for checks).</summary>
    public CustomerDisplayState Current => _model.State;

    /// <summary>Takes the devices of this computer; switching the display off closes it.</summary>
    public void Configure(HardwareSettings settings, string? shopName)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var screenChanged = settings.CustomerDisplayScreen != _settings.CustomerDisplayScreen;
        _settings = settings;
        _shop = shopName;
        _failed = false;
        _noScreen = false;
        if (!settings.CustomerDisplay || screenChanged)
        {
            Close();
        }
    }

    /// <summary>Shows a screen. The welcome screen does not replace a thank-you until <see cref="ThanksTime"/> has passed.</summary>
    public void Show(CustomerDisplayState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Stage == CustomerDisplayStage.Welcome && _model.State.Stage == CustomerDisplayStage.Thanks && _timer?.IsEnabled == true)
        {
            return;
        }

        _model.State = state;
        StopTimer();
        if (state.Stage == CustomerDisplayStage.Thanks)
        {
            _timer = new DispatcherTimer { Interval = ThanksTime };
            _timer.Tick += (_, _) =>
            {
                StopTimer();
                _model.State = CustomerDisplayText.Idle(_shop);
            };
            _timer.Start();
        }

        // The screens are looked up once after each change of settings, not on every key press.
        if (IsOn && _window is null && !_noScreen)
        {
            Safely(() => _noScreen = !EnsureWindow(Screens.ForCustomerDisplay(_settings.CustomerDisplayScreen), preview: false));
        }
    }

    /// <summary>The welcome screen (after a thank-you only once <see cref="ThanksTime"/> has passed).</summary>
    public void ShowIdle() => Show(CustomerDisplayText.Idle(_shop));

    /// <summary>
    /// For Settings › Devices: shows a sample item and then the thank-you on the chosen screen, or, without a second
    /// screen, in a window on this screen. Returns what happened, in plain words.
    /// </summary>
    public string Test(string? screenName, string? shopName)
    {
        var screen = Screens.ForCustomerDisplay(screenName);
        var shown = false;
        Safely(() =>
        {
            shown = EnsureWindow(screen, preview: screen is null);
            if (!shown)
            {
                return;
            }

            Show(CustomerDisplayText.Item(shopName, "1056", "Ladies Formal Heel", "38", "Black", null, 1, 3_500m, 1, 3_500m));
            var step = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            step.Tick += (_, _) =>
            {
                step.Stop();
                Show(CustomerDisplayText.Thanks(shopName, 3_500m, 1_500m, 0m));
            };
            step.Start();

            // A test of a display that is not switched on (or the preview window) closes by itself.
            var end = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
            end.Tick += (_, _) =>
            {
                end.Stop();
                if (!IsOn || screen is null)
                {
                    Close();
                }
                else
                {
                    StopTimer();
                    ShowIdle();
                }
            };
            end.Start();
        });
        return !shown
            ? "The customer display could not be shown. The till works without it."
            : screen is null
                ? "No second screen was found, so the customer display is shown in a window on this screen. Connect the customer screen and test again."
                : $"The customer display is on {screen.Text}: a sample item now, the thank-you in a few seconds.";
    }

    public void Close()
    {
        StopTimer();
        if (_window is { } window)
        {
            _window = null;
            Safely(window.Close);
        }
    }

    private bool EnsureWindow(ScreenInfo? screen, bool preview)
    {
        if (_window is not null)
        {
            return true;
        }

        if (screen is null && !preview)
        {
            if (!_noScreenLogged)
            {
                _noScreenLogged = true;
                Log.Information("Customer display is on, but no second screen is connected; it stays off");
            }

            return false;
        }

        var window = new CustomerDisplayWindow { DataContext = _model };
        if (screen is not null)
        {
            window.WindowStyle = WindowStyle.None;
            window.ResizeMode = ResizeMode.NoResize;
            window.SourceInitialized += (_, _) => Screens.MoveTo(new WindowInteropHelper(window).Handle, screen);
        }
        else
        {
            window.Title = "Customer display (preview: no second screen found)";
            window.ShowInTaskbar = true;
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_window, window))
            {
                _window = null;
            }
        };
        _window = window;
        window.Show();
        return true;
    }

    private void StopTimer()
    {
        _timer?.Stop();
        _timer = null;
    }

    /// <summary>Runs a display action; a failure is logged and switches the display off for this session.</summary>
    private void Safely(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (DeviceErrors.IsDeviceFailure(ex))
        {
            Log.Warning(ex, "Customer display failed; it is off until the till is opened again");
            _failed = true;
            _window = null;
        }
    }
}
