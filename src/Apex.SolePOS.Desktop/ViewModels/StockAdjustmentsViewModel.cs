using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Inventory;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Domain.Inventory;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record AdjustmentRow(AdjustmentListItem Item, string When, string Pieces, string Value);

/// <summary>
/// Stock adjustments: damaged, missing, found, written-off, repaired and sample pieces and corrections. People who may
/// approve adjustments post at once; others send them to a manager, who approves or rejects them here.
/// </summary>
public sealed partial class StockAdjustmentsViewModel : PageViewModel
{
    private readonly IStockAdjustmentService _adjustments;
    private readonly IStockService _stock;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;

    public StockAdjustmentsViewModel(IStockAdjustmentService adjustments, IStockService stock, IProductService products, CurrentSession session, DialogService dialogs,
        DisplayTimeZone timeZone)
    {
        _adjustments = adjustments;
        _stock = stock;
        _dialogs = dialogs;
        _timeZone = timeZone;
        CanAdjust = session.HasPermission(Permissions.InventoryAdjustStock);
        CanApprove = session.HasPermission(Permissions.InventoryApproveAdjustment);
        CanSeeCost = session.HasPermission(Permissions.DashboardPurchaseCosts);
        Entry = new StockEntryViewModel(products, stock, op => RunAsync(op));
        _reason = Reasons[0];
        _filter = Filters[0];
        SelectedTab = CanAdjust ? 0 : 1;
    }

    public override string Title => "Stock Adjustments";
    public override string Subtitle => "Damaged, missing, found and sample pieces and corrections. Every change is kept in the stock ledger.";
    public override bool HasUnsavedChanges => Entry.HasLines;

    public bool CanAdjust { get; }
    public bool CanApprove { get; }
    public bool CanSeeCost { get; }
    public StockEntryViewModel Entry { get; }
    public string SubmitText => CanApprove ? "Post adjustment" : "Send for approval";

    public ObservableCollection<WarehouseOption> Warehouses { get; } = [];
    public ObservableCollection<AdjustmentRow> Adjustments { get; } = [];
    public ObservableCollection<AdjustmentLineItem> SelectedLines { get; } = [];

    public IReadOnlyList<Choice<AdjustmentReason>> Reasons { get; } =
        [.. AdjustmentReasons.Selectable.Select(r => new Choice<AdjustmentReason>(r, AdjustmentReasons.Describe(r)))];

    public IReadOnlyList<Choice<AdjustmentListFilter>> Filters { get; } =
    [
        new(AdjustmentListFilter.All, "All adjustments"), new(AdjustmentListFilter.AwaitingApproval, "Waiting for approval"),
        new(AdjustmentListFilter.Posted, "Posted"), new(AdjustmentListFilter.Rejected, "Rejected"),
    ];

    [ObservableProperty] private int _selectedTab;
    [ObservableProperty] private WarehouseOption? _warehouse;
    [ObservableProperty] private Choice<AdjustmentReason> _reason;
    [ObservableProperty] private string? _notes;
    [ObservableProperty] private Choice<AdjustmentListFilter> _filter;
    [ObservableProperty] private AdjustmentRow? _selected;
    [ObservableProperty] private string? _selectedSummary;
    [ObservableProperty] private string? _rejectionReason;
    [ObservableProperty] private bool _canDecide;
    [ObservableProperty] private string _waitingText = string.Empty;

    public string ReasonHelp => AdjustmentReasons.Explain(Reason.Value) + (AdjustmentReasons.Direction(Reason.Value) == AdjustmentDirection.Either
        ? ", for example 3 or -2."
        : ".");

    public override async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            if (Warehouses.Count == 0)
            {
                foreach (var warehouse in await _stock.GetWarehousesAsync())
                {
                    Warehouses.Add(warehouse);
                }

                Warehouse ??= Warehouses.FirstOrDefault();
            }

            await RefreshListAsync();
        });
    }

    partial void OnWarehouseChanged(WarehouseOption? value)
    {
        Entry.WarehouseId = value?.Id;
        _ = RunAsync(Entry.ReloadAsync);
    }

    partial void OnReasonChanged(Choice<AdjustmentReason> value)
    {
        var damaged = AdjustmentReasons.SourceState(value.Value) == StockState.Damaged;
        var minus = AdjustmentReasons.Direction(value.Value) == AdjustmentDirection.Either;
        if (Entry.HasLines && (damaged != Entry.ShowDamaged || minus != Entry.AllowMinus))
        {
            // The list was typed for another kind of stock or sign: start it again.
            Entry.Clear();
            StatusMessage = "The list was emptied because the reason changed what the quantities mean.";
        }

        Entry.ShowDamaged = damaged;
        Entry.AllowMinus = minus;
        OnPropertyChanged(nameof(ReasonHelp));
        _ = RunAsync(Entry.ReloadAsync);
    }

    partial void OnFilterChanged(Choice<AdjustmentListFilter> value) => _ = RunAsync(RefreshListAsync);

    partial void OnSelectedChanged(AdjustmentRow? value) => _ = RunAsync(ShowSelectedAsync);

    [RelayCommand]
    private Task ReloadListAsync() => RunAsync(RefreshListAsync);

    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (Warehouse is null)
        {
            ErrorMessage = "Choose the stock location.";
            return;
        }

        if (!Entry.HasLines)
        {
            ErrorMessage = "Find an article and put at least one size on the list.";
            return;
        }

        var pieces = Entry.TotalPieces;
        var heading = CanApprove ? "Post this adjustment?" : "Send this adjustment for approval?";
        var message = $"{Reason.Text}: {pieces:N0} piece{(pieces == 1 ? string.Empty : "s")} in {Entry.Lines.Count} size{(Entry.Lines.Count == 1 ? string.Empty : "s")} at {Warehouse.Name}."
            + (CanApprove ? " The stock changes now and the change cannot be undone (only corrected by another adjustment)." : " The stock changes when a manager approves it.");
        if (!_dialogs.Confirm(heading, message, CanApprove ? "Post" : "Send"))
        {
            return;
        }

        AdjustmentResult? result = null;
        var ok = await RunAsync(async () =>
        {
            result = await _adjustments.SubmitAsync(new AdjustmentRequest(Warehouse.Id, Reason.Value,
                [.. Entry.Lines.Select(l => new AdjustmentLineInput(l.VariantId, l.Quantity))], Notes));
        });
        if (ok && result is not null)
        {
            Entry.Clear();
            Notes = null;
            StatusMessage = result.IsPosted
                ? $"Adjustment {result.Number} posted: {Pieces(result.Pieces)}." + (result.JournalNumber is null ? string.Empty : $" Accounts entry {result.JournalNumber}.")
                : $"Sent for approval: {Pieces(result.Pieces)}. The stock changes when a manager approves it.";
            await RunAsync(RefreshListAsync, StatusMessage);
        }
    }

    [RelayCommand]
    private async Task ApproveAsync()
    {
        if (Selected is not { Item.IsAwaitingApproval: true } row)
        {
            return;
        }

        if (!_dialogs.Confirm("Approve this adjustment?", $"{row.Item.ReasonText}: {row.Pieces} at {row.Item.Warehouse}, entered by {row.Item.RequestedBy}. The stock changes now.",
                "Approve"))
        {
            return;
        }

        AdjustmentResult? result = null;
        if (await RunAsync(async () => result = await _adjustments.ApproveAsync(row.Item.Id)))
        {
            var message = $"Adjustment {result!.Number} approved and posted.";
            await RunAsync(RefreshListAsync, message);
        }
    }

    [RelayCommand]
    private async Task RejectAsync()
    {
        if (Selected is not { Item.IsAwaitingApproval: true } row)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(RejectionReason))
        {
            ErrorMessage = "Type why the adjustment is rejected, so the person who entered it knows.";
            return;
        }

        if (await RunAsync(() => _adjustments.RejectAsync(row.Item.Id, RejectionReason)))
        {
            RejectionReason = null;
            await RunAsync(RefreshListAsync, "Adjustment rejected. The stock did not change.");
        }
    }

    [RelayCommand]
    private void ClearList()
    {
        if (Entry.HasLines && !_dialogs.Confirm("Empty the list?", "The sizes on the list will be removed. Nothing has been posted.", "Empty the list", "Keep"))
        {
            return;
        }

        Entry.Clear();
    }

    private async Task RefreshListAsync()
    {
        var selectedId = Selected?.Item.Id;
        var items = await _adjustments.GetListAsync(Filter.Value);
        Adjustments.Clear();
        foreach (var item in items)
        {
            Adjustments.Add(new AdjustmentRow(item, _timeZone.Format(item.CreatedAtUtc, "dd-MMM-yyyy hh:mm tt"), item.PiecesChanged.ToString("+#,##0;-#,##0;0", CultureInfo.InvariantCulture),
                item.Value is { } value ? Amounts.Format(value) : string.Empty));
        }

        var waiting = items.Count(i => i.IsAwaitingApproval);
        WaitingText = waiting == 0 ? string.Empty : $"{waiting} adjustment{(waiting == 1 ? " is" : "s are")} waiting for approval.";
        Selected = Adjustments.FirstOrDefault(a => a.Item.Id == selectedId);
        if (Selected is null)
        {
            SelectedLines.Clear();
            SelectedSummary = null;
            CanDecide = false;
        }
    }

    private async Task ShowSelectedAsync()
    {
        SelectedLines.Clear();
        CanDecide = false;
        if (Selected is not { } row)
        {
            SelectedSummary = null;
            return;
        }

        var details = await _adjustments.GetDetailsAsync(row.Item.Id);
        foreach (var line in details.Lines)
        {
            SelectedLines.Add(line);
        }

        var who = row.Item.Status switch
        {
            "Posted" => $"Entered by {row.Item.RequestedBy}, approved by {row.Item.ApprovedBy}.",
            "Rejected" => $"Entered by {row.Item.RequestedBy}, rejected by {row.Item.ApprovedBy}: {details.RejectionReason}",
            _ => $"Entered by {row.Item.RequestedBy}; waiting for a manager.",
        };
        SelectedSummary = $"{row.Item.Number ?? "Not numbered yet"} · {row.Item.ReasonText} · {row.Item.Warehouse}. {who}"
            + (string.IsNullOrWhiteSpace(row.Item.Notes) ? string.Empty : $" Note: {row.Item.Notes}")
            + (details.JournalNumber is null ? string.Empty : $" Accounts entry {details.JournalNumber}.")
            + (AdjustmentReasons.MovesBetweenStates(row.Item.Reason)
                ? row.Item.Reason == AdjustmentReason.Damaged
                    ? " The pieces left good stock and went to damaged stock, so the total stock value did not change."
                    : " The pieces left damaged stock and went back to good stock, so the total stock value did not change."
                : string.Empty);
        CanDecide = CanApprove && row.Item.IsAwaitingApproval;
    }

    private static string Pieces(int count) => $"{Math.Abs(count):N0} piece{(Math.Abs(count) == 1 ? string.Empty : "s")}";
}
