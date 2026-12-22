using System.Collections.ObjectModel;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record AuditRow(string Time, string User, string Activity, string Details, string Computer, string Code)
{
    public string EventId { get; init; } = string.Empty;
    public string Where { get; init; } = string.Empty;
    public string? Entity { get; init; }
    public string? OldValues { get; init; }
    public string? NewValues { get; init; }
    public string? Reason { get; init; }
    public string? ApprovedBy { get; init; }
    public bool HasChanges => OldValues is not null || NewValues is not null;
}

/// <summary>An entry of the activity filter (Code is null for "All activities").</summary>
public sealed record ActivityOption(string? Code, string Name)
{
    public override string ToString() => Name;
}

public sealed partial class AuditLogViewModel(IAuditLogService auditLogService, DisplayTimeZone timeZone) : PageViewModel
{
    public const int PageSize = 500;

    public override string Title => "Audit Logs";
    public override string Subtitle => "A permanent record of sign-ins, account and permission changes, prices, stock, sales, money and settings. Entries cannot be changed or deleted.";
    public ObservableCollection<AuditRow> Entries { get; } = [];

    public IReadOnlyList<ActivityOption> Activities { get; } =
    [
        new(null, "All activities"),
        .. AuditActions.Descriptions.OrderBy(d => d.Value, StringComparer.CurrentCulture).Select(d => new ActivityOption(d.Key, d.Value)),
    ];

    [ObservableProperty] private string? _searchText;
    [ObservableProperty] private ActivityOption? _selectedActivity;
    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty] private bool _hasFilter;

    /// <summary>The entry whose full details are shown below the list.</summary>
    [ObservableProperty] private AuditRow? _selectedEntry;

    public override Task LoadAsync()
    {
        SelectedActivity ??= Activities[0];
        return SearchAsync();
    }

    partial void OnSelectedActivityChanged(ActivityOption? value) => _ = SearchAsync();

    [RelayCommand]
    private Task SearchAsync() => RunAsync(async () =>
    {
        var items = await auditLogService.GetRecentAsync(SearchText, PageSize, SelectedActivity?.Code);
        Entries.Clear();
        foreach (var item in items)
        {
            Entries.Add(new AuditRow(timeZone.Format(item.OccurredAtUtc, "dd-MMM-yyyy  hh:mm:ss tt"), item.Username ?? "—",
                AuditActions.Describe(item.Action), item.Details ?? string.Empty, item.MachineName, item.Action)
            {
                EventId = item.Id.ToString(),
                Where = string.Join(" · ", new[] { item.Branch, item.Counter, item.MachineName }.Where(s => !string.IsNullOrEmpty(s))),
                Entity = item.EntityType is null ? null : $"{item.EntityType} {item.EntityId}".Trim(),
                OldValues = item.OldValues,
                NewValues = item.NewValues,
                Reason = item.Reason,
                ApprovedBy = item.ApprovedBy,
            });
        }

        SelectedEntry = Entries.FirstOrDefault();
        HasFilter = !string.IsNullOrWhiteSpace(SearchText) || SelectedActivity?.Code is not null;
        Summary = items.Count switch
        {
            0 => string.Empty,
            PageSize => $"Showing the latest {PageSize} entries (Pakistan time). Search to narrow them down.",
            _ => $"{items.Count} entries (Pakistan time), newest first.",
        };
    });

    [RelayCommand]
    private Task ClearFiltersAsync()
    {
        SearchText = null;
        if (SelectedActivity != Activities[0])
        {
            SelectedActivity = Activities[0]; // triggers a search
            return Task.CompletedTask;
        }

        return SearchAsync();
    }
}
