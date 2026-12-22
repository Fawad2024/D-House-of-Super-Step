using System.Collections.ObjectModel;
using System.IO;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Promotions;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>The Reports tab of the Promotions page: what the offers sold and cost, on the screen and in Excel.</summary>
public sealed partial class PromotionReportsViewModel : AccountsTabViewModel
{
    private static readonly Option<Guid?> Every = new(null, "All offers");
    private readonly IPromotionReportService _reports;
    private readonly IPromotionService _promotions;
    private readonly DialogService _dialogs;
    private bool _changing;

    public PromotionReportsViewModel(IPromotionReportService reports, IPromotionService promotions, DialogService dialogs, CurrentSession session, DisplayTimeZone timeZone, TimeProvider timeProvider)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        (_reports, _promotions, _dialogs) = (reports, promotions, dialogs);
        CanExport = session.HasPermission(Permissions.DataExport);
        _report = Reports[0];
        (_from, _to) = (new DateTime(Today.Year, Today.Month, 1), Today);
    }

    public IReadOnlyList<PromotionReportInfo> Reports { get; } = PromotionReportService.Catalog;
    public ObservableCollection<Option<Guid?>> Offers { get; } = [];
    public bool CanExport { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChooseOffer))]
    private PromotionReportInfo _report;

    [ObservableProperty] private Option<Guid?>? _offer;
    [ObservableProperty] private DateTime? _from;
    [ObservableProperty] private DateTime? _to;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTable), nameof(Heading))]
    private ReportTable? _table;

    [ObservableProperty] private string? _note;

    public bool CanChooseOffer => Report.Kind != PromotionReportKind.Collections;
    public bool HasTable => Table is { Rows.Count: > 0 };
    public string Heading => Table is { } t ? $"{t.Title} · {t.Subtitle}" : string.Empty;
    private Guid? Chosen => CanChooseOffer ? Offer?.Value : null;

    partial void OnReportChanged(PromotionReportInfo value) => Reload();

    partial void OnOfferChanged(Option<Guid?>? value) => Reload();

    private void Reload()
    {
        if (!_changing && Offers.Count > 0)
        {
            _ = ShowAsync();
        }
    }

    protected override async Task ReadAsync()
    {
        await ReadOffersAsync();
        var info = Report;
        var table = await _reports.RunAsync(info.Kind, DayOf(From), DayOf(To), Chosen);
        if (Report == info) // otherwise another report was chosen meanwhile
        {
            (Table, Note) = (table, table.Rows.Count > 0 ? table.Note : "There is nothing to show for these days.");
        }
    }

    private async Task ReadOffersAsync()
    {
        List<Option<Guid?>> options = [Every, .. (await _promotions.GetOffersAsync()).Select(p => new Option<Guid?>(p.Id, p.Name))];
        if (options.SequenceEqual(Offers))
        {
            return;
        }

        var chosen = Offer?.Value;
        _changing = true;
        Offers.Clear();
        foreach (var option in options)
        {
            Offers.Add(option);
        }

        Offer = Offers.FirstOrDefault(o => o.Value == chosen) ?? Every;
        _changing = false;
    }

    [RelayCommand]
    private Task ShowAsync() => RunAsync(ReadAsync);

    [RelayCommand]
    private async Task ExportAsync()
    {
        using var buffer = new MemoryStream();
        if (!await RunAsync(() => _reports.ExportAsync(Report.Kind, DayOf(From), DayOf(To), Chosen, buffer))
            || _dialogs.PickSpreadsheetToSave("Save the report", $"{Report.Name} {To:yyyy-MM-dd}.xlsx") is not { } path)
        {
            return;
        }

        await RunAsync(() => File.WriteAllBytesAsync(path, buffer.ToArray()), $"Saved to {path}");
    }
}
