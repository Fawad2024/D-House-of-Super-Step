using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Finance;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public enum QuickPeriod
{
    Today = 0,
    Yesterday = 1,
    ThisMonth = 2,
    LastMonth = 3,
    ThisYear = 4,
    LastYear = 5,
    Custom = 6,
}

/// <summary>
/// The Reports tab and the Books tab: choose a report and a period, see it and save it to Excel. Above the profit and
/// loss statement the result is also told in plain sentences.
/// </summary>
public sealed partial class FinancialReportsViewModel : AccountsTabViewModel
{
    private readonly IFinancialReportService _reports;
    private readonly IBusinessProfileService _business;
    private readonly DialogService _dialogs;
    private int _yearStart = BusinessProfile.DefaultFinancialYearStartMonth;
    private Guid? _wantedAccount;
    private bool _prepared;
    private bool _changing;

    public FinancialReportsViewModel(IFinancialReportService reports, IBusinessProfileService business, CurrentSession session, DialogService dialogs, TimeProvider timeProvider,
        DisplayTimeZone timeZone)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        _reports = reports;
        _business = business;
        _dialogs = dialogs;
        CanExport = session.HasPermission(Permissions.DataExport);
        _report = Reports[0];
        _period = Periods[2];
        (_from, _to, _asOf) = (new DateTime(Today.Year, Today.Month, 1), Today, Today);
    }

    /// <summary>Which half of the catalogue this tab shows.</summary>
    internal void Use(FinancialReportGroup group)
    {
        Reports = [.. FinancialReportService.Catalog.Where(r => r.Group == group)];
        _changing = true;
        Report = Reports[0];
        _changing = false;
    }

    /// <summary>Shows the ledger of an account when the tab loads next.</summary>
    internal void ShowLedger(Guid accountId)
    {
        _changing = true;
        Report = Reports.First(r => r.Kind == FinancialReportKind.GeneralLedger);
        _wantedAccount = accountId;
        _changing = false;
    }

    public IReadOnlyList<FinancialReportInfo> Reports { get; private set; } = FinancialReportService.Catalog;
    public ObservableCollection<Choice<DateOnly>> Years { get; } = [];
    public ObservableCollection<AccountOption> Accounts { get; } = [];
    public bool CanExport { get; }

    public IReadOnlyList<Choice<QuickPeriod>> Periods { get; } =
    [
        new(QuickPeriod.Today, "Today"),
        new(QuickPeriod.Yesterday, "Yesterday"),
        new(QuickPeriod.ThisMonth, "This month"),
        new(QuickPeriod.LastMonth, "Last month"),
        new(QuickPeriod.ThisYear, "This financial year"),
        new(QuickPeriod.LastYear, "Last financial year"),
        new(QuickPeriod.Custom, "Choose dates"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsRange), nameof(NeedsDates), nameof(NeedsYear), nameof(NeedsDay), nameof(NeedsAccount))]
    private FinancialReportInfo _report;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsDates))]
    private Choice<QuickPeriod> _period;

    [ObservableProperty] private DateTime? _from;
    [ObservableProperty] private DateTime? _to;
    [ObservableProperty] private DateTime? _asOf;
    [ObservableProperty] private Choice<DateOnly>? _year;
    [ObservableProperty] private AccountOption? _account;
    [ObservableProperty] private string? _plainWords;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTable), nameof(Heading), nameof(Note))]
    private ReportTable? _table;

    public bool HasTable => Table is { Rows.Count: > 0 };
    public string Heading => Table is { } t ? $"{t.Title} · {t.Subtitle}" : string.Empty;

    public string? Note => Table switch
    {
        { Rows.Count: 0 } => string.Join(" ", new[] { "There is nothing to show for this period.", Table.Note }.OfType<string>()),
        { } table => table.Note,
        _ => null,
    };

    public bool NeedsRange => Report.Period == FinancialReportPeriod.Range;
    public bool NeedsDates => NeedsRange && Period.Value == QuickPeriod.Custom;
    public bool NeedsYear => Report.Period == FinancialReportPeriod.FinancialYear;
    public bool NeedsDay => Report.Period == FinancialReportPeriod.AsOf;
    public bool NeedsAccount => Report.NeedsAccount;

    partial void OnReportChanged(FinancialReportInfo value) => Reload();

    partial void OnPeriodChanged(Choice<QuickPeriod> value)
    {
        if (value.Value != QuickPeriod.Custom)
        {
            Reload();
        }
    }

    partial void OnYearChanged(Choice<DateOnly>? value) => Reload();

    partial void OnAccountChanged(AccountOption? value) => Reload();

    partial void OnAsOfChanged(DateTime? value) => Reload();

    private void Reload()
    {
        if (!_changing && _prepared)
        {
            _ = ShowAsync();
        }
    }

    private (DateOnly From, DateOnly To) Days()
    {
        var today = DateOnly.FromDateTime(Today);
        var month = new DateOnly(today.Year, today.Month, 1);
        var year = FiscalCalendar.YearOf(today, _yearStart);
        return Report.Period switch
        {
            FinancialReportPeriod.FinancialYear => (Year?.Value ?? year.Start, Year?.Value ?? year.Start),
            FinancialReportPeriod.AsOf => (DayOf(AsOf), DayOf(AsOf)),
            FinancialReportPeriod.Now => (today, today),
            _ => Period.Value switch
            {
                QuickPeriod.Today => (today, today),
                QuickPeriod.Yesterday => (today.AddDays(-1), today.AddDays(-1)),
                QuickPeriod.LastMonth => (month.AddMonths(-1), month.AddDays(-1)),
                QuickPeriod.ThisYear => (year.Start, today),
                QuickPeriod.LastYear => FiscalCalendar.YearOf(year.Start.AddDays(-1), _yearStart),
                QuickPeriod.Custom => From is null || To is null ? throw new AppValidationException("Choose both dates.") : (DayOf(From), DayOf(To)),
                _ => (month, today),
            },
        };
    }

    protected override async Task ReadAsync()
    {
        if (!_prepared)
        {
            _yearStart = (await _business.GetAsync())?.Details.FinancialYearStartMonth ?? _yearStart;
            var year = FiscalCalendar.YearOf(DateOnly.FromDateTime(Today), _yearStart);
            for (var i = 0; i < 6; i++)
            {
                var (start, end) = FiscalCalendar.YearOf(year.Start.AddYears(-i), _yearStart);
                Years.Add(new Choice<DateOnly>(start, start.Year == end.Year ? $"{start.Year}" : $"{start.Year}-{end.Year % 100:00}"));
            }

            Year = Years[0];
            _prepared = true;
        }

        if (NeedsAccount)
        {
            await LoadAccountsAsync();
        }

        var info = Report;
        var (from, to) = Days();
        var table = await _reports.RunAsync(info.Kind, from, to, NeedsAccount ? Account?.Id : null);
        var words = info.Kind == FinancialReportKind.ProfitAndLoss ? Tell(await _reports.GetProfitAsync(from, to)) : null;
        if (Report == info) // otherwise another report was chosen meanwhile
        {
            (PlainWords, Table) = (words, table);
        }
    }

    private async Task LoadAccountsAsync()
    {
        var accounts = await _reports.GetLedgerAccountsAsync();
        var wanted = _wantedAccount ?? Account?.Id;
        _wantedAccount = null;
        _changing = true;
        if (!accounts.SequenceEqual(Accounts))
        {
            Accounts.Clear();
            foreach (var account in accounts)
            {
                Accounts.Add(account);
            }
        }

        Account = Accounts.FirstOrDefault(a => a.Id == wanted) ?? Accounts.FirstOrDefault();
        _changing = false;
    }

    /// <summary>The result of a period as the owner would say it.</summary>
    internal static string Tell(ProfitFigures p)
    {
        ArgumentNullException.ThrowIfNull(p);
        if (p == ProfitFigures.Zero)
        {
            return "Nothing was sold or spent in this period.";
        }

        var margin = p.GrossMargin is { } m and > 0 ? $" ({m.ToString("0.#", CultureInfo.InvariantCulture)} of every 100 rupees)" : string.Empty;
        var sold = p.NetRevenue == 0 && p.CostOfGoodsSold == 0
            ? "Nothing was sold."
            : $"After discounts and returns, sales were {Amounts.Format(p.NetRevenue)}. The goods cost {Amounts.Format(p.CostOfGoodsSold)}, which leaves "
              + (p.GrossProfit < 0 ? $"a loss of {Amounts.Format(-p.GrossProfit)}." : $"{Amounts.Format(p.GrossProfit)}{margin}.");
        var spent = p.OperatingExpenses == 0 ? " No expenses were entered." : $" Running the shop cost {Amounts.Format(p.OperatingExpenses)}.";
        return sold + spent + p.NetProfit switch
        {
            > 0 => $" In the end the shop earned {Amounts.Format(p.NetProfit)}.",
            < 0 => $" In the end the shop lost {Amounts.Format(-p.NetProfit)}.",
            _ => " In the end the shop neither earned nor lost.",
        };
    }

    [RelayCommand]
    private Task ShowAsync() => RunAsync(ReadAsync);

    [RelayCommand]
    private async Task ExportAsync()
    {
        var (from, to) = (default(DateOnly), default(DateOnly));
        if (!await RunAsync(() =>
            {
                (from, to) = Days();
                return Task.CompletedTask;
            }))
        {
            return;
        }

        if (_dialogs.PickSpreadsheetToSave("Save the report", $"{Report.Name.Replace(':', ' ')} {to:yyyy-MM-dd}.xlsx") is not { } path)
        {
            return;
        }

        if (await RunAsync(async () =>
            {
                using var buffer = new MemoryStream();
                await _reports.ExportAsync(Report.Kind, from, to, NeedsAccount ? Account?.Id : null, buffer);
                await File.WriteAllBytesAsync(path, buffer.ToArray());
            }, $"Saved to {path}") && _dialogs.Confirm("Report saved", $"The report was saved to\n{path}", "Open it", "Close"))
        {
            await RunAsync(() =>
            {
                DialogService.OpenFile(path);
                return Task.CompletedTask;
            }, $"Saved to {path}");
        }
    }
}
