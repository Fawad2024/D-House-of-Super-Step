using System.Collections.ObjectModel;
using System.IO;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>A customer to choose for a report; null = all of them.</summary>
public sealed record CustomerOption(Guid? Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>The Reports tab of the Customers page: customer ledgers, who owes what and loyalty points, on the screen and in Excel.</summary>
public sealed partial class CustomerReportsViewModel : AccountsTabViewModel
{
    private static readonly CustomerOption Everyone = new(null, "All customers");
    private readonly ICustomerReportService _reports;
    private readonly ICustomerService _customers;
    private readonly DialogService _dialogs;
    private bool _changing;

    public CustomerReportsViewModel(ICustomerReportService reports, ICustomerService customers, DialogService dialogs, CurrentSession session, DisplayTimeZone timeZone, TimeProvider timeProvider)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        (_reports, _customers, _dialogs) = (reports, customers, dialogs);
        CanExport = session.HasPermission(Permissions.DataExport);
        _report = Reports[0];
        (_from, _to) = (new DateTime(Today.Year, Today.Month, 1), Today);
    }

    public IReadOnlyList<CustomerReportInfo> Reports { get; } = CustomerReportService.Catalog;
    public ObservableCollection<CustomerOption> Customers { get; } = [];
    public bool CanExport { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsCustomer))]
    private CustomerReportInfo _report;

    [ObservableProperty] private CustomerOption? _customer;
    [ObservableProperty] private DateTime? _from;
    [ObservableProperty] private DateTime? _to;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTable), nameof(Heading))]
    private ReportTable? _table;

    [ObservableProperty] private string? _note;

    public bool NeedsCustomer => Report.NeedsCustomer || Report.CanFilterCustomer;
    public bool HasTable => Table is { Rows.Count: > 0 };
    public string Heading => Table is { } t ? $"{t.Title} · {t.Subtitle}" : string.Empty;

    partial void OnReportChanged(CustomerReportInfo value) => Reload();

    partial void OnCustomerChanged(CustomerOption? value) => Reload();

    private void Reload()
    {
        if (!_changing && Customers.Count > 0)
        {
            _ = ShowAsync();
        }
    }

    private (DateOnly From, DateOnly To) Days() => Report.HasPeriod ? (DayOf(From), DayOf(To)) : (DateOnly.FromDateTime(Today), DateOnly.FromDateTime(Today));

    protected override async Task ReadAsync()
    {
        await ReadCustomersAsync();
        var info = Report;
        var chosen = NeedsCustomer ? Customer?.Id : null;
        if (info.NeedsCustomer && chosen is null)
        {
            (Table, Note) = (null, "Choose the customer to see the ledger.");
            return;
        }

        var (from, to) = Days();
        var table = await _reports.RunAsync(info.Kind, from, to, chosen);
        if (Report == info) // otherwise another report was chosen meanwhile
        {
            (Table, Note) = (table, table.Rows.Count > 0 ? table.Note : string.Join(" ", new[] { "There is nothing to show.", table.Note }.OfType<string>()));
        }
    }

    private async Task ReadCustomersAsync()
    {
        List<CustomerOption> options = [Everyone, .. (await _customers.GetListAsync()).Select(c => new CustomerOption(c.Id, $"{c.Name} · {c.Phone ?? c.Code}"))];
        if (options.SequenceEqual(Customers))
        {
            return;
        }

        var chosen = Customer?.Id;
        _changing = true;
        Customers.Clear();
        foreach (var option in options)
        {
            Customers.Add(option);
        }

        Customer = Customers.FirstOrDefault(c => c.Id == chosen) ?? Everyone;
        _changing = false;
    }

    [RelayCommand]
    private Task ShowAsync() => RunAsync(ReadAsync);

    [RelayCommand]
    private async Task ExportAsync()
    {
        using var buffer = new MemoryStream();
        if (!await RunAsync(async () =>
            {
                var (from, to) = Days();
                await _reports.ExportAsync(Report.Kind, from, to, NeedsCustomer ? Customer?.Id : null, buffer);
            }) || _dialogs.PickSpreadsheetToSave("Save the report", $"{Report.Name} {To:yyyy-MM-dd}.xlsx") is not { } path)
        {
            return;
        }

        await RunAsync(() => File.WriteAllBytesAsync(path, buffer.ToArray()), $"Saved to {path}");
    }
}
