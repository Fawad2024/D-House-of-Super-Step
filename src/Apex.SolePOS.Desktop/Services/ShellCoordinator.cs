using System.ComponentModel;
using System.Windows;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.ViewModels;
using Apex.SolePOS.Desktop.Views;
using Apex.SolePOS.Domain.Identity;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// Moves the application between its top-level windows: first-run setup → sign-in → main window → sign-in …
/// Closing any window with the title-bar button exits the application (after asking about unsaved changes).
/// The sign-in and setup windows always use the light theme; the main window uses the signed-in user's theme.
/// </summary>
public sealed class ShellCoordinator(IServiceProvider services, ISetupService setupService, ThemeService themes, DialogService dialogs,
    CurrentSession session, AutomaticBackupScheduler backupScheduler, DesktopDeployment deployment,
    UpdateCheckScheduler updateScheduler)
{
    private Window? _current;
    private bool _switching;
    private bool _exiting;
    private bool _registerAfterSignIn;

    public async Task StartAsync()
    {
        // Network mode: nothing works without the server, and nothing is ever saved anywhere else instead.
        if (deployment.Connection is { } connection && await connection.CheckHealthAsync() is { Healthy: false } health)
        {
            ShowConnection(health.Message, back: null);
            return;
        }

        try
        {
            if (await setupService.IsSetupRequiredAsync())
            {
                if (deployment.NeedsServerConnection)
                {
                    ShowConnection(null, ReturnToSetup, connectFirst: true);
                }
                else
                {
                    ShowSetup();
                }
            }
            else
            {
                await ShowLoginAsync();
            }
        }
        catch (ServerUnavailableException ex)
        {
            ShowConnection(ex.Message, back: null);
            return;
        }

        // Automatic backups run whenever the application is open (they do nothing until an administrator sets them up).
        // In network mode the server makes the backups of the central database.
        if (!deployment.IsNetwork)
        {
            backupScheduler.Start();
            updateScheduler.Start(); // downloads new versions, unless an administrator switched that off
        }
    }

    /// <summary>
    /// The server connection window: from the sign-in or setup window (<paramref name="back"/> returns there), or at
    /// start-up when the server cannot be reached (<paramref name="problem"/>; "Try again" continues when it answers).
    /// Saving a new connection restarts the program with it.
    /// </summary>
    private void ShowConnection(string? problem, Func<Task>? back, bool connectFirst = false)
    {
        themes.Apply(UiTheme.Light);
        var vm = services.GetRequiredService<ConnectionViewModel>();
        if (problem is not null)
        {
            vm.ShowProblem(problem);
        }

        if (connectFirst)
        {
            vm.UseServer = true; // the installer was told that this computer works with the shop server
        }

        var window = new ConnectionWindow { DataContext = vm };
        vm.RetryRequested += async (_, _) =>
        {
            if (deployment.Connection is { } connection && await connection.CheckHealthAsync() is { Healthy: false } again)
            {
                vm.ShowProblem(again.Message);
                return;
            }

            await StartAsync();
        };
        if (back is not null)
        {
            vm.BackRequested += async (_, _) => await back();
        }

        vm.Saved += (_, _) =>
        {
            _exiting = true;
            App.Restart();
        };
        Show(window);
    }

    private Task ReturnToSetup()
    {
        ShowSetup();
        return Task.CompletedTask;
    }

    private void ShowSetup()
    {
        var vm = services.GetRequiredService<SetupViewModel>();
        var window = new SetupWindow { DataContext = vm };
        vm.Completed += async (_, _) =>
        {
            // A computer that set the shop up on the server becomes its first counter at the owner's first sign-in.
            _registerAfterSignIn = deployment.IsNetwork;
            await ShowLoginAsync();
        };
        vm.ConnectionRequested += (_, _) => ShowConnection(null, ReturnToSetup);
        window.Closing += (_, e) =>
        {
            if (_switching || !vm.HasUnsavedChanges)
            {
                return;
            }

            var close = vm.IsSaved
                ? dialogs.Confirm(
                    "Close without the recovery key?",
                    "Setup is saved, but you have not confirmed that you wrote down the recovery key. Without it, a forgotten owner password cannot be reset. " +
                    "After signing in you can create a new key from 'Change password'.",
                    confirmText: "Close anyway", cancelText: "Go back", destructive: true)
                : dialogs.Confirm(
                    "Leave setup?",
                    "Setup is not finished. If you close now, what you entered is not saved and setup starts again next time.",
                    confirmText: "Close setup", cancelText: "Continue setup", destructive: true);
            e.Cancel = !close;
        };
        Show(window);
    }

    private async Task ShowLoginAsync(string? signedOutReason = null)
    {
        themes.Apply(UiTheme.Light);
        var vm = services.GetRequiredService<LoginViewModel>();
        var window = new LoginWindow { DataContext = vm };
        vm.LoggedIn += async (_, _) => await ShowMainAsync();
        vm.ConnectionRequested += (_, _) => ShowConnection(null, () => ShowLoginAsync());
        Show(window);
        await vm.LoadAsync();
        if (signedOutReason is not null)
        {
            vm.ShowSignedOutReason(signedOutReason);
        }
    }

    private async Task ShowMainAsync()
    {
        themes.Apply(session.CurrentUser?.Theme ?? UiTheme.Light);
        var vm = services.GetRequiredService<MainViewModel>();
        var window = new MainWindow { DataContext = vm };
        vm.LoggedOut += async (_, _) => await ShowLoginAsync(vm.SignOutReason);
        window.Closing += (_, e) => OnMainWindowClosing(window, vm, e);
        Show(window);
        await vm.InitializeAsync();
        if (_registerAfterSignIn)
        {
            _registerAfterSignIn = false;
            await RegisterFirstCounterAsync();
        }
    }

    /// <summary>Network mode, right after setup: this computer becomes Counter 1 (with its own key from the server).</summary>
    private async Task RegisterFirstCounterAsync()
    {
        try
        {
            var terminals = services.GetRequiredService<Application.Network.ITerminalService>();
            var overview = await terminals.GetOverviewAsync();
            if (overview.ThisComputerCounter is null && overview.Counters.FirstOrDefault(c => c.IsActive && c.Computer is null) is { } counter)
            {
                var registration = await terminals.RegisterThisComputerAsync(counter.Id);
                dialogs.ShowSuccess($"This computer is now {registration.Counter}. Other counters are added on the Counters and Computers page.", "Counter registered");
            }
        }
        catch (Exception ex) when (ex is AppValidationException or PermissionDeniedException or ServerUnavailableException)
        {
            Log.Warning(ex, "This computer could not be registered as the first counter");
            dialogs.ShowError($"{ex.Message} Register this computer on the Counters and Computers page.", "Counter not registered");
        }
    }

    private async void OnMainWindowClosing(Window window, MainViewModel vm, CancelEventArgs e)
    {
        if (_switching || _exiting)
        {
            return;
        }

        e.Cancel = true;
        if (!vm.ConfirmDiscardUnsavedChanges("Close the application"))
        {
            return;
        }

        // The backup when closing (if switched on), then record the sign-out in the audit log, then exit.
        _exiting = true;
        try
        {
            var title = window.Title;
            window.Title = "Saving a backup before closing…";
            window.IsEnabled = false;
            System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
            string? backupProblem;
            try
            {
                // Network mode: the server backs up the central database; this computer has no data of its own.
                backupProblem = deployment.IsNetwork ? null : await backupScheduler.RunClosingBackupAsync();
            }
            finally
            {
                System.Windows.Input.Mouse.OverrideCursor = null;
                window.Title = title;
            }

            if (backupProblem is not null)
            {
                dialogs.ShowError($"{backupProblem} The program will now close; make a backup from Backup and Restore next time.", "Backup when closing");
            }

            await vm.SignOutAsync(returnToSignIn: false);
        }
        finally
        {
            Log.Information("Main window closed by the user; exiting");
            System.Windows.Application.Current.Shutdown();
        }
    }

    private void Show(Window next)
    {
        var previous = _current;
        _current = next;
        System.Windows.Application.Current.MainWindow = next;
        themes.ApplyTitleBar(next);
        next.Closed += OnWindowClosed;
        next.Show();
        next.Activate();

        if (previous is not null)
        {
            _switching = true;
            try
            {
                previous.Close();
            }
            finally
            {
                _switching = false;
            }
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (!_switching && !_exiting && ReferenceEquals(sender, _current))
        {
            Log.Information("Window closed by the user; exiting");
            System.Windows.Application.Current.Shutdown();
        }
    }
}
