using System.ComponentModel.DataAnnotations;
using Apex.SolePOS.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>
/// Base of every view model: busy indicator, user-facing error/success messages and inline validation
/// (validation attributes on fields marked [NotifyDataErrorInfo] are checked as the user types).
/// The application services always validate again; inline validation only gives earlier, clearer feedback.
/// </summary>
public abstract partial class ViewModelBase : ObservableValidator
{
    public const string FixFieldsMessage = "Please correct the highlighted fields.";

    protected ViewModelBase()
    {
        // Once the user has corrected every highlighted field, the "correct the highlighted fields" banner goes away.
        ErrorsChanged += (_, _) =>
        {
            if (!HasErrors && ErrorMessage == FixFieldsMessage)
            {
                ErrorMessage = null;
            }
        };
    }

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _statusMessage;

    /// <summary>Closes the error/success banner.</summary>
    [RelayCommand]
    private void DismissMessages()
    {
        ErrorMessage = null;
        StatusMessage = null;
    }

    /// <summary>
    /// Runs an operation with a busy indicator. Business-rule and permission errors are shown to the user;
    /// anything unexpected is logged and a generic message is shown.
    /// </summary>
    protected async Task<bool> RunAsync(Func<Task> operation, string? successMessage = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ErrorMessage = null;
        StatusMessage = null;
        IsBusy = true;
        try
        {
            await operation();
            if (successMessage is not null)
            {
                StatusMessage = successMessage; // otherwise a message set by the operation itself stays
            }

            return true;
        }
        catch (Exception ex)
        {
            if (UserMessages.TryGet(ex, out var message))
            {
                Log.Information("Operation in {ViewModel} rejected: {Message}", GetType().Name, message);
                if (ex is not (Application.Common.AppValidationException or Domain.Common.DomainException
                    or Application.Common.PermissionDeniedException or Application.Common.NotFoundException))
                {
                    Log.Warning(ex, "Environment problem in {ViewModel}", GetType().Name);
                }
            }
            else
            {
                Log.Error(ex, "Unexpected error in {ViewModel}", GetType().Name);
            }

            ErrorMessage = message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Validates the named properties (all validated properties when none are given). Shows a banner and returns
    /// false when any is invalid.
    /// </summary>
    protected bool ValidateFields(params string[] propertyNames)
    {
        ArgumentNullException.ThrowIfNull(propertyNames);
        if (propertyNames.Length == 0)
        {
            ValidateAllProperties();
        }
        else
        {
            foreach (var name in propertyNames)
            {
                var property = GetType().GetProperty(name) ?? throw new ArgumentException($"Unknown property {name}.", nameof(propertyNames));
                ValidateProperty(property.GetValue(this), name);
            }
        }

        var invalid = propertyNames.Length == 0 ? HasErrors : propertyNames.Any(n => GetErrors(n).Any());
        if (invalid)
        {
            StatusMessage = null;
            ErrorMessage = FixFieldsMessage;
        }
        else if (ErrorMessage == FixFieldsMessage)
        {
            ErrorMessage = null;
        }

        return !invalid;
    }

    /// <summary>Removes validation messages, e.g. after a form was saved and emptied.</summary>
    protected void ResetValidation() => ClearErrors();
}

/// <summary>A page shown in the main window's content area.</summary>
public abstract partial class PageViewModel : ViewModelBase
{
    public abstract string Title { get; }

    /// <summary>One line under the page title explaining what the page is for.</summary>
    public virtual string Subtitle => string.Empty;

    /// <summary>
    /// True while the page holds typed-in changes that are not saved. The main window keeps such pages open in memory
    /// when the user moves to another page (so nothing is lost) and asks before signing out or closing.
    /// </summary>
    public virtual bool HasUnsavedChanges => false;

    /// <summary>Loads or refreshes the page's data (also F5). Must not overwrite unsaved changes.</summary>
    public virtual Task LoadAsync() => Task.CompletedTask;

    /// <summary>The page's Refresh button.</summary>
    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    /// <summary>
    /// Called when the user leaves the page. Passwords and other secrets typed into the page are cleared here:
    /// drafts are kept, secrets are not.
    /// </summary>
    public virtual void OnNavigatedFrom()
    {
    }
}

/// <summary>Validation rules shared by the forms (the same rules the application services enforce).</summary>
public static class FieldRules
{
    public static ValidationResult? Username(string? value, ValidationContext context) =>
        Domain.Identity.User.CheckUsername(value) is { } error ? new ValidationResult(error) : ValidationResult.Success;

    public static ValidationResult? Required(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return string.IsNullOrWhiteSpace(value)
            ? new ValidationResult($"Enter the {(context.DisplayName ?? context.MemberName ?? "value").ToLowerInvariant()}.")
            : ValidationResult.Success;
    }
}
