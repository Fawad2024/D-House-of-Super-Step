using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Tax;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Tax;
using Apex.SolePOS.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>A tax group as listed on the page.</summary>
public sealed record TaxGroupRow(TaxGroupItem Item, string Next, string History)
{
    public string Status => Item.IsActive ? "In use" : "Switched off";
}

/// <summary>A queued FBR document as listed on the page.</summary>
public sealed record FbrQueueRow(FbrQueueItem Item, string Queued, string Amount, string Tax, string NextTry);

public sealed record FbrAttemptRow(FbrAttemptItem Item, string When);

public sealed record FbrReconciliationLine(FbrReconciliationRow Item, string Posted, string Amount, string Tax)
{
    public string Kind => Item.Kind == FbrDocumentKind.Sale ? "Sale" : "Return";
    public string Difference => Item.AmountsDiffer ? "Amounts differ" : string.Empty;
}

/// <summary>
/// Tax and FBR: tax groups with their rates by date, the tax rules, and the optional FBR reporting (checklist, setup,
/// queue, error history and reconciliation). The services check every permission; the page only hides what cannot be used.
/// </summary>
public sealed partial class TaxViewModel : PageViewModel
{
    private readonly ITaxService _tax;
    private readonly IFbrService _fbr;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private bool _loading;

    public TaxViewModel(ITaxService tax, IFbrService fbr, DialogService dialogs, DisplayTimeZone timeZone, TimeProvider time, CurrentSession session)
    {
        _tax = tax;
        _fbr = fbr;
        _dialogs = dialogs;
        _timeZone = timeZone;
        CanManage = session.HasPermission(Permissions.TaxManage);
        var today = DateOnly.FromDateTime(timeZone.ToLocal(time.GetUtcNow().UtcDateTime));
        _rateFrom = today.ToDateTime(TimeOnly.MinValue);
        _reportTo = today.ToDateTime(TimeOnly.MinValue);
        _reportFrom = new DateOnly(today.Year, today.Month, 1).ToDateTime(TimeOnly.MinValue);
        _rounding = RoundingChoices[0];
        _discounts = DiscountChoices[0];
        _basis = BasisChoices[0];
        _queueFilter = QueueFilters[0];
    }

    public override string Title => "Tax and FBR";
    public override string Subtitle => "Tax groups and rates, the tax rules, and optional FBR reporting.";
    public override bool HasUnsavedChanges => HasUnsavedRules || HasUnsavedFbr;

    public bool CanManage { get; }

    [ObservableProperty]
    private int _selectedTab;

    [ObservableProperty]
    private string _registrationText = string.Empty;

    [ObservableProperty]
    private bool _chargesTax;

    [ObservableProperty]
    private string? _fbrWarning;

    // ---- Tax groups ---------------------------------------------------------------------------------------------------

    public ObservableCollection<TaxGroupRow> Groups { get; } = [];

    public IReadOnlyList<Choice<bool>> BasisChoices { get; } =
    [
        new(true, "The price includes the tax"),
        new(false, "The tax is added to the price"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedGroup), nameof(GroupFormHeading), nameof(SaveGroupText), nameof(IsNewGroup))]
    [NotifyCanExecuteChangedFor(nameof(AddRateCommand))]
    private TaxGroupRow? _selectedGroup;

    public bool HasSelectedGroup => SelectedGroup is not null;
    public bool IsNewGroup => SelectedGroup is null;
    public string GroupFormHeading => SelectedGroup is { } g ? $"Change \"{g.Item.Name}\"" : "New tax group";
    public string SaveGroupText => SelectedGroup is null ? "Add tax group" : "Save changes";

    [ObservableProperty]
    private string _groupName = string.Empty;

    [ObservableProperty]
    private string _groupRate = string.Empty;

    [ObservableProperty]
    private Choice<bool> _basis;

    [ObservableProperty]
    private bool _groupExempt;

    [ObservableProperty]
    private bool _groupActive = true;

    [ObservableProperty]
    private string _newRate = string.Empty;

    [ObservableProperty]
    private DateTime? _rateFrom;

    public ObservableCollection<NamedOption> Categories { get; } = [];
    public ObservableCollection<NamedOption> GroupChoices { get; } = [];

    [ObservableProperty]
    private NamedOption? _assignCategory;

    [ObservableProperty]
    private NamedOption? _assignGroup;

    partial void OnSelectedGroupChanged(TaxGroupRow? value)
    {
        if (value is null)
        {
            return;
        }

        GroupName = value.Item.Name;
        GroupRate = TaxService.Percent(value.Item.RateToday).TrimEnd('%');
        Basis = BasisChoices.First(c => c.Value == value.Item.PricesIncludeTax);
        GroupExempt = value.Item.IsExempt;
        GroupActive = value.Item.IsActive;
    }

    [RelayCommand]
    private void NewGroup()
    {
        SelectedGroup = null;
        GroupName = string.Empty;
        GroupRate = string.Empty;
        Basis = BasisChoices[0];
        GroupExempt = false;
        GroupActive = true;
    }

    [RelayCommand]
    private async Task SaveGroupAsync()
    {
        var rate = 0m;
        if (!GroupExempt && SelectedGroup is null && !TryPercent(GroupRate, out rate))
        {
            ErrorMessage = "Type the tax rate as a number from 0 to 100, for example 18.";
            return;
        }

        var input = new TaxGroupInput(GroupName, rate, Basis.Value, GroupExempt, GroupActive);
        var editing = SelectedGroup;
        var done = editing is null
            ? await RunAsync(() => _tax.AddGroupAsync(input), $"Tax group \"{GroupName.Trim()}\" added. Put articles in it from the product form or below.")
            : await RunAsync(() => _tax.ChangeGroupAsync(editing.Item.Id, input), "Tax group saved. Sales already made keep the tax they were made with.");
        if (done)
        {
            await ReloadAsync(editing?.Item.Id);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedGroup))]
    private async Task AddRateAsync()
    {
        if (SelectedGroup is not { } group)
        {
            return;
        }

        if (!TryPercent(NewRate, out var rate))
        {
            ErrorMessage = "Type the new rate as a number from 0 to 100, for example 18.";
            return;
        }

        if (RateFrom is not { } from)
        {
            ErrorMessage = "Choose the day the new rate starts.";
            return;
        }

        var day = DateOnly.FromDateTime(from);
        if (!_dialogs.Confirm("Change the tax rate",
                $"\"{group.Item.Name}\" will be charged at {TaxService.Percent(rate)} from {day.ToString(DateFormats.Date, CultureInfo.InvariantCulture)}. "
                + "Sales of earlier days keep their rate. Has the accountant confirmed the new rate?", "Change rate"))
        {
            return;
        }

        if (await RunAsync(() => _tax.AddRateAsync(group.Item.Id, rate, day), "New rate saved."))
        {
            NewRate = string.Empty;
            await ReloadAsync(group.Item.Id);
        }
    }

    [RelayCommand]
    private async Task AssignAsync()
    {
        if (AssignCategory is not { } category)
        {
            ErrorMessage = "Choose the product category.";
            return;
        }

        var group = AssignGroup;
        var count = 0;
        if (await RunAsync(async () => count = await _tax.AssignCategoryAsync(category.Id, group?.Id)))
        {
            StatusMessage = count == 0
                ? "Nothing changed: every article of the category was already in that group."
                : $"{count} articles put in {(group is null ? "no tax group" : $"\"{group.Name}\"")}.";
            await ReloadAsync(SelectedGroup?.Item.Id);
        }
    }

    // ---- Tax rules ----------------------------------------------------------------------------------------------------

    public IReadOnlyList<Choice<TaxRounding>> RoundingChoices { get; } =
    [
        new(TaxRounding.PerLine, "Round the tax of each item (the usual way)"),
        new(TaxRounding.PerBill, "Round the tax once for the whole bill"),
    ];

    public IReadOnlyList<Choice<DiscountTaxTreatment>> DiscountChoices { get; } =
    [
        new(DiscountTaxTreatment.AfterDiscount, "Tax on the price after discounts (the usual way)"),
        new(DiscountTaxTreatment.OnFullPrice, "Tax on the full price before discounts"),
    ];

    [ObservableProperty]
    private Choice<TaxRounding> _rounding;

    [ObservableProperty]
    private Choice<DiscountTaxTreatment> _discounts;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveRulesCommand))]
    private bool _hasUnsavedRules;

    partial void OnRoundingChanged(Choice<TaxRounding> value) => HasUnsavedRules = !_loading;

    partial void OnDiscountsChanged(Choice<DiscountTaxTreatment> value) => HasUnsavedRules = !_loading;

    [RelayCommand(CanExecute = nameof(HasUnsavedRules))]
    private async Task SaveRulesAsync()
    {
        if (await RunAsync(() => _tax.SaveSettingsAsync(new TaxSettings(Rounding.Value, Discounts.Value)), "Tax rules saved. They apply to new sales."))
        {
            HasUnsavedRules = false;
        }
    }

    // ---- FBR ----------------------------------------------------------------------------------------------------------

    public ObservableCollection<FbrCheck> Checklist { get; } = [];

    [ObservableProperty]
    private bool _canGoLive;

    [ObservableProperty]
    private bool _isLive;

    [ObservableProperty]
    private string _fbrStatusText = string.Empty;

    [ObservableProperty]
    private string _queueText = string.Empty;

    [ObservableProperty]
    private string? _lastTestText;

    [ObservableProperty]
    private bool _requiredByLaw;

    [ObservableProperty]
    private bool _registrationConfirmed;

    [ObservableProperty]
    private bool _requirementsVerified;

    [ObservableProperty]
    private string? _apiDocument;

    [ObservableProperty]
    private string? _posId;

    [ObservableProperty]
    private string? _endpoint;

    [ObservableProperty]
    private string? _secret;

    [ObservableProperty]
    private string _secretHint = "Saved for this computer only and never shown again.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveFbrCommand))]
    private bool _hasUnsavedFbr;

    partial void OnRequiredByLawChanged(bool value) => HasUnsavedFbr = !_loading;
    partial void OnRegistrationConfirmedChanged(bool value) => HasUnsavedFbr = !_loading;
    partial void OnRequirementsVerifiedChanged(bool value) => HasUnsavedFbr = !_loading;
    partial void OnApiDocumentChanged(string? value) => HasUnsavedFbr = !_loading;
    partial void OnPosIdChanged(string? value) => HasUnsavedFbr = !_loading;
    partial void OnEndpointChanged(string? value) => HasUnsavedFbr = !_loading;
    partial void OnSecretChanged(string? value) => HasUnsavedFbr = !_loading && !string.IsNullOrEmpty(value);

    [RelayCommand(CanExecute = nameof(HasUnsavedFbr))]
    private async Task SaveFbrAsync() => await SaveFbrAsync(IsLive ? FbrMode.Live : FbrMode.Off, "FBR setup saved.");

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        if (HasUnsavedFbr)
        {
            ErrorMessage = "Save the FBR setup first; the test uses the saved details.";
            return;
        }

        FbrTestResult? result = null;
        if (await RunAsync(async () => result = await _fbr.TestConnectionAsync()))
        {
            await LoadFbrAsync();
            if (result is { Passed: true })
            {
                StatusMessage = "The connection test with FBR passed.";
            }
            else
            {
                ErrorMessage = $"The connection test did not pass: {result?.Message}";
            }
        }
    }

    [RelayCommand]
    private async Task GoLiveAsync()
    {
        if (!_dialogs.Confirm("Turn on FBR reporting",
                "From now on every sale and return is put in the FBR queue and sent to FBR. Only do this once the accountant has confirmed that the business must "
                + "report to FBR and the connection test has passed.", "Turn on"))
        {
            return;
        }

        await SaveFbrAsync(FbrMode.Live, "FBR reporting is live. New sales and returns are sent to FBR.");
    }

    [RelayCommand]
    private async Task TurnOffAsync()
    {
        if (_dialogs.Confirm("Turn off FBR reporting", "New sales and returns will no longer be sent to FBR. Documents already in the queue stay there.", "Turn off",
                destructive: true))
        {
            await SaveFbrAsync(FbrMode.Off, "FBR reporting is off. Sales go on as normal shop receipts.");
        }
    }

    private async Task SaveFbrAsync(FbrMode mode, string message)
    {
        var settings = new FbrSettings(mode, RequiredByLaw, RegistrationConfirmed, RequirementsVerified, ApiDocument, PosId, Endpoint, false, null);
        var secret = Secret;
        if (await RunAsync(() => _fbr.SaveAsync(settings, secret), message))
        {
            Secret = null;
            await LoadFbrAsync();
        }
    }

    // ---- FBR queue and reconciliation ---------------------------------------------------------------------------------

    public IReadOnlyList<Choice<FbrSubmissionStatus?>> QueueFilters { get; } =
    [
        new(null, "All documents"),
        new(FbrSubmissionStatus.Waiting, "Waiting"),
        new(FbrSubmissionStatus.Rejected, "Refused by FBR"),
        new(FbrSubmissionStatus.Accepted, "Accepted by FBR"),
    ];

    [ObservableProperty]
    private Choice<FbrSubmissionStatus?> _queueFilter;

    public ObservableCollection<FbrQueueRow> Queue { get; } = [];
    public ObservableCollection<FbrAttemptRow> Attempts { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendAgainCommand))]
    private FbrQueueRow? _selectedSubmission;

    async partial void OnQueueFilterChanged(Choice<FbrSubmissionStatus?> value)
    {
        if (!_loading)
        {
            await LoadQueueAsync();
        }
    }

    async partial void OnSelectedSubmissionChanged(FbrQueueRow? value)
    {
        Attempts.Clear();
        if (value is null)
        {
            return;
        }

        IReadOnlyList<FbrAttemptItem> attempts = [];
        if (await RunAsync(async () => attempts = await _fbr.GetAttemptsAsync(value.Item.Id)))
        {
            foreach (var attempt in attempts)
            {
                Attempts.Add(new FbrAttemptRow(attempt, _timeZone.Format(attempt.AttemptedAtUtc, DateFormats.DateTimeSeconds)));
            }
        }
    }

    private bool CanSendAgain() => CanManage && SelectedSubmission?.Item.Status == FbrSubmissionStatus.Rejected;

    [RelayCommand(CanExecute = nameof(CanSendAgain))]
    private async Task SendAgainAsync()
    {
        if (SelectedSubmission is { } row && await RunAsync(() => _fbr.SendAgainAsync(row.Item.Id), $"{row.Item.DocumentNumber} is back in the FBR queue."))
        {
            await LoadQueueAsync();
        }
    }

    [ObservableProperty]
    private DateTime? _reportFrom;

    [ObservableProperty]
    private DateTime? _reportTo;

    public ObservableCollection<FbrReconciliationLine> Reconciliation { get; } = [];

    [ObservableProperty]
    private string? _reconciliationSummary;

    [RelayCommand]
    private async Task ReconcileAsync()
    {
        if (ReportFrom is not { } from || ReportTo is not { } to)
        {
            ErrorMessage = "Choose the period.";
            return;
        }

        FbrReconciliation? result = null;
        if (await RunAsync(async () => result = await _fbr.ReconcileAsync(DateOnly.FromDateTime(from), DateOnly.FromDateTime(to))) && result is not null)
        {
            Reconciliation.Clear();
            foreach (var row in result.Rows)
            {
                Reconciliation.Add(new FbrReconciliationLine(row, _timeZone.Format(row.PostedAtUtc, DateFormats.DateTime), TillMath.Rs(row.Amount), TillMath.Rs(row.Tax)));
            }

            ReconciliationSummary = result.Summary;
        }
    }

    // ---- Loading ------------------------------------------------------------------------------------------------------

    public override async Task LoadAsync() => await ReloadAsync(null);

    private async Task ReloadAsync(Guid? keepGroup)
    {
        var done = StatusMessage; // "Tax group saved." stays on the screen while the page is read again
        await RunAsync(async () =>
        {
            var overview = await _tax.GetOverviewAsync();
            RegistrationText = overview.StatusText;
            ChargesTax = overview.ChargesTax;
            Groups.Clear();
            foreach (var group in overview.Groups)
            {
                var next = group.NextChange is { EffectiveFrom: { } day } change
                    ? $"{TaxService.Percent(change.RatePercent)} from {day.ToString(DateFormats.Date, CultureInfo.InvariantCulture)}"
                    : string.Empty;
                var history = string.Join(" · ", group.Rates.Select(r =>
                    r.EffectiveFrom is { } from ? $"{TaxService.Percent(r.RatePercent)} from {from.ToString(DateFormats.Date, CultureInfo.InvariantCulture)}" : $"{TaxService.Percent(r.RatePercent)} at first"));
                Groups.Add(new TaxGroupRow(group, next, group.IsExempt ? "Exempt" : history));
            }

            _loading = true;
            try
            {
                Rounding = RoundingChoices.First(c => c.Value == overview.Settings.Rounding);
                Discounts = DiscountChoices.First(c => c.Value == overview.Settings.Discounts);
            }
            finally
            {
                _loading = false;
            }

            HasUnsavedRules = false;
            Replace(GroupChoices, await _tax.GetGroupChoicesAsync());
            if (CanManage && Categories.Count == 0)
            {
                Replace(Categories, await _tax.GetCategoryChoicesAsync());
            }

            await LoadFbrAsync();
            await LoadQueueAsync();
        }, done);

        SelectedGroup = keepGroup is { } id ? Groups.FirstOrDefault(g => g.Item.Id == id) : null;
        if (SelectedGroup is null)
        {
            NewGroup();
        }
    }

    private async Task LoadFbrAsync()
    {
        var overview = await _fbr.GetOverviewAsync();
        var s = overview.Settings;
        _loading = true;
        try
        {
            RequiredByLaw = s.RequiredByLaw;
            RegistrationConfirmed = s.RegistrationConfirmed;
            RequirementsVerified = s.RequirementsVerified;
            ApiDocument = s.ApiDocument;
            PosId = s.PosId;
            Endpoint = s.Endpoint;
            Secret = null;
        }
        finally
        {
            _loading = false;
        }

        HasUnsavedFbr = false;
        SecretHint = s.HasSecret ? "A credential is saved (never shown). Type a new one only to replace it." : "Saved encrypted for this computer only and never shown again.";
        IsLive = s.IsLive;
        CanGoLive = overview.CanGoLive && !s.IsLive;
        FbrWarning = overview.Warning;
        FbrStatusText = s.IsLive
            ? "FBR reporting is live: every new sale and return is put in the queue and sent to FBR."
            : "FBR reporting is off. Sales and receipts work as normal shop billing; nothing is sent to FBR.";
        QueueText = $"{overview.Waiting} waiting · {overview.Rejected} refused · {overview.Accepted} accepted";
        LastTestText = s.LastTest is { } test
            ? $"Last connection test {_timeZone.Format(test.AtUtc, DateFormats.DateTime)}: {(test.Passed ? "passed" : "did not pass")}. {test.Message}"
            : null;
        Replace(Checklist, overview.Checklist);
    }

    private async Task LoadQueueAsync()
    {
        var items = await _fbr.GetQueueAsync(QueueFilter.Value);
        Queue.Clear();
        foreach (var item in items)
        {
            Queue.Add(new FbrQueueRow(item, _timeZone.Format(item.QueuedAtUtc, DateFormats.DateTime), TillMath.Rs(item.Amount), TillMath.Rs(item.Tax),
                item.NextAttemptAtUtc is { } next && item.Status == FbrSubmissionStatus.Waiting ? _timeZone.Format(next, DateFormats.DayAndTime) : string.Empty));
        }
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }

    internal static bool TryPercent(string? text, out decimal rate)
    {
        var clean = (text ?? string.Empty).Trim().TrimEnd('%').Trim();
        return decimal.TryParse(clean, NumberStyles.Number, CultureInfo.InvariantCulture, out rate) && rate is >= 0 and <= 100 && decimal.Round(rate, 4) == rate;
    }
}
