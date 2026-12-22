using System.ComponentModel;
using System.Windows;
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
public sealed class ShellCoordinator(IServiceProvider services, SetupService setupService, ThemeService themes, DialogService dialogs,
    CurrentSession session, AutomaticBackupScheduler backupScheduler)
{
    private Window? _current;
    private bool _switching;
    private bool _exiting;

    public async Task StartAsync()
    {
        if (await setupService.IsSetupRequiredAsync())
        {
            ShowSetup();
        }
        else
        {
            await ShowLoginAsync();
        }

        // Automatic backups run whenever the application is open (they do nothing until an administrator sets them up).
        backupScheduler.Start();
    }

    private void ShowSetup()
    {
        var vm = services.GetRequiredService<SetupViewModel>();
        var window = new SetupWindow { DataContext = vm };
        vm.Completed += async (_, _) => await ShowLoginAsync();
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
                backupProblem = await backupScheduler.RunClosingBackupAsync();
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
