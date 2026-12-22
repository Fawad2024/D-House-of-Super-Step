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

public sealed record TransferRow(TransferListItem Item, string When);

/// <summary>A line of the selected transfer; while it is being received, the pieces that arrived are typed in.</summary>
public sealed partial class TransferLineRow(TransferLineItem line) : ObservableObject
{
    public TransferLineItem Line { get; } = line;
    public string ReceivedText => Line.Received?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    [ObservableProperty] private string _arrived = line.Quantity.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Stock transfers between locations and branches: Draft → Approved (stock reserved) → Dispatched (on the way) →
/// Received → Completed. Pieces that never arrive are written off when a manager completes the transfer.
/// </summary>
public sealed partial class StockTransfersViewModel : PageViewModel
{
    private readonly IStockTransferService _transfers;
    private readonly IWarehouseService _locations;
    private readonly IStockService _stock;
    private readonly DialogService _dialogs;
    private readonly DisplayTimeZone _timeZone;
    private IReadOnlyList<WarehouseOption> _targets = [];

    public StockTransfersViewModel(IStockTransferService transfers, IWarehouseService locations, IStockService stock, IProductService products, CurrentSession session,
        DialogService dialogs, DisplayTimeZone timeZone)
    {
        _transfers = transfers;
        _locations = locations;
        _stock = stock;
        _dialogs = dialogs;
        _timeZone = timeZone;
        CanTransfer = session.HasPermission(Permissions.InventoryTransferStock);
        CanApprove = session.HasPermission(Permissions.InventoryApproveTransfer);
        CanSeeCost = session.HasPermission(Permissions.DashboardPurchaseCosts);
        Entry = new StockEntryViewModel(products, stock, op => RunAsync(op));
        _filter = Filters[0];
        SelectedTab = CanTransfer ? 0 : 1;
    }

    public override string Title => "Stock Transfers";
    public override string Subtitle => "Move stock between shops and store rooms. Stock on the way is kept apart until it arrives.";
    public override bool HasUnsavedChanges => Entry.HasLines;

    public bool CanTransfer { get; }
    public bool CanApprove { get; }
    public bool CanSeeCost { get; }
    public StockEntryViewModel Entry { get; }

    public ObservableCollection<WarehouseOption> FromLocations { get; } = [];
    public ObservableCollection<WarehouseOption> ToLocations { get; } = [];
    public ObservableCollection<TransferRow> Transfers { get; } = [];
    public ObservableCollection<TransferLineRow> SelectedLines { get; } = [];

    public IReadOnlyList<Choice<TransferListFilter>> Filters { get; } =
    [
        new(TransferListFilter.Open, "Open transfers"), new(TransferListFilter.Incoming, "Coming to this branch"),
        new(TransferListFilter.Completed, "Completed and cancelled"), new(TransferListFilter.All, "All transfers"),
    ];

    [ObservableProperty] private int _selectedTab;
    [ObservableProperty] private WarehouseOption? _from;
    [ObservableProperty] private WarehouseOption? _to;
    [ObservableProperty] private string? _notes;
    [ObservableProperty] private Choice<TransferListFilter> _filter;
    [ObservableProperty] private TransferRow? _selected;
    [ObservableProperty] private string? _selectedSummary;
    [ObservableProperty] private string? _selectedHistory;
    [ObservableProperty] private bool _canApproveSelected;
    [ObservableProperty] private bool _canDispatchSelected;
    [ObservableProperty] private bool _canReceiveSelected;
    [ObservableProperty] private bool _canCompleteSelected;
    [ObservableProperty] private bool _canCancelSelected;

    public override async Task LoadAsync()
    {
        await RunAsync(async () =>
        {
            _targets = await _locations.GetTransferTargetsAsync();
            var current = From?.Id;
            FromLocations.Clear();
            foreach (var location in (await _stock.GetWarehousesAsync()))
            {
                FromLocations.Add(location);
            }

            From = FromLocations.FirstOrDefault(l => l.Id == current) ?? FromLocations.FirstOrDefault();
            FillTargets();
            await RefreshListAsync();
        });
    }

    partial void OnFromChanged(WarehouseOption? value)
    {
        FillTargets();
        Entry.WarehouseId = value?.Id;
        _ = RunAsync(Entry.ReloadAsync);
    }

    partial void OnFilterChanged(Choice<TransferListFilter> value) => _ = RunAsync(RefreshListAsync);

    partial void OnSelectedChanged(TransferRow? value) => _ = RunAsync(ShowSelectedAsync);

    private void FillTargets()
    {
        var current = To?.Id;
        ToLocations.Clear();
        foreach (var target in _targets.Where(t => t.Id != From?.Id))
        {
            ToLocations.Add(target with { Name = target.BranchName is null ? target.Name : $"{target.Name} ({target.BranchName})" });
        }

        To = ToLocations.FirstOrDefault(t => t.Id == current) ?? ToLocations.FirstOrDefault();
    }

    [RelayCommand]
    private Task ReloadListAsync() => RunAsync(RefreshListAsync);

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (From is null || To is null)
        {
            ErrorMessage = ToLocations.Count == 0
                ? "There is only one stock location. Add another (for example a store room) on the Stock page first."
                : "Choose where the stock comes from and where it goes.";
            return;
        }

        if (!Entry.HasLines)
        {
            ErrorMessage = "Find an article and put at least one size on the list.";
            return;
        }

        Guid id = default;
        var pieces = Entry.TotalPieces;
        if (!await RunAsync(async () => id = await _transfers.CreateAsync(new TransferRequest(From.Id, To.Id,
                [.. Entry.Lines.Select(l => new TransferLineInput(l.VariantId, l.Quantity))], Notes))))
        {
            return;
        }

        Entry.Clear();
        Notes = null;
        var message = $"Transfer of {Pieces(pieces)} from {From.Name} to {To.Name} saved.";
        if (CanApprove && _dialogs.Confirm("Approve the transfer now?", "Approving gives it a number and reserves the pieces so they are not sold before they leave.",
                "Approve", "Later"))
        {
            string? number = null;
            if (await RunAsync(async () => number = await _transfers.ApproveAsync(id)))
            {
                message = $"Transfer {number} approved: {Pieces(pieces)} reserved at {From.Name}. Dispatch it when the stock leaves.";
            }
        }
        else if (!CanApprove)
        {
            message += " A manager approves it before the stock leaves.";
        }

        Filter = Filters[0];
        SelectedTab = 1;
        await RunAsync(RefreshListAsync, message);
        Selected = Transfers.FirstOrDefault(t => t.Item.Id == id);
    }

    [RelayCommand]
    private Task ApproveAsync() => ActAsync("Approve this transfer?", $"It gets its number and the pieces are reserved at {Selected?.Item.From}.", "Approve",
        async id => $"Transfer {await _transfers.ApproveAsync(id)} approved.");

    [RelayCommand]
    private Task DispatchAsync() => ActAsync("Has the stock left?", $"The pieces leave {Selected?.Item.From} now and are on the way to {Selected?.Item.To} until they are received there.",
        "Dispatch", async id =>
        {
            await _transfers.DispatchAsync(id);
            return "Transfer dispatched: the stock is on the way.";
        });

    [RelayCommand]
    private async Task ReceiveAsync()
    {
        if (Selected is not { } row)
        {
            return;
        }

        var received = new List<TransferReceiptLine>();
        foreach (var line in SelectedLines)
        {
            if (!int.TryParse(line.Arrived.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var arrived) || arrived > line.Line.Quantity)
            {
                ErrorMessage = $"{line.Line.ArticleNumber} {line.Line.Variant}: type from 0 to {line.Line.Quantity} pieces received.";
                return;
            }

            received.Add(new TransferReceiptLine(line.Line.LineId, arrived));
        }

        var missing = SelectedLines.Sum(l => l.Line.Quantity) - received.Sum(r => r.ReceivedQuantity);
        if (!_dialogs.Confirm("Receive the stock?", missing == 0
                ? "Everything arrived: the pieces go into stock here and the transfer is completed."
                : $"{Pieces(missing)} did not arrive. What arrived goes into stock; a manager then completes the transfer, writing off the rest.", "Receive"))
        {
            return;
        }

        TransferStage stage = default;
        if (await RunAsync(async () => stage = await _transfers.ReceiveAsync(row.Item.Id, received)))
        {
            await RunAsync(RefreshListAsync, stage == TransferStage.Completed ? "Stock received; the transfer is complete." : "Stock received. A manager completes the transfer.");
        }
    }

    [RelayCommand]
    private Task CompleteAsync() => ActAsync("Complete the transfer?", "Pieces that did not arrive are written off as missing. This cannot be undone.", "Complete",
        async id =>
        {
            await _transfers.CompleteAsync(id);
            return "Transfer completed.";
        });

    [RelayCommand]
    private Task CancelTransferAsync() => ActAsync("Cancel this transfer?", "Reserved pieces become available again. Nothing has left yet.", "Cancel transfer",
        async id =>
        {
            await _transfers.CancelAsync(id);
            return "Transfer cancelled.";
        }, destructive: true);

    [RelayCommand]
    private void ClearList()
    {
        if (Entry.HasLines && !_dialogs.Confirm("Empty the list?", "The sizes on the list will be removed. Nothing has been saved.", "Empty the list", "Keep"))
        {
            return;
        }

        Entry.Clear();
    }

    private async Task ActAsync(string heading, string message, string confirm, Func<Guid, Task<string>> action, bool destructive = false)
    {
        if (Selected is not { } row || !_dialogs.Confirm(heading, message, confirm, "Back", destructive))
        {
            return;
        }

        string? result = null;
        if (await RunAsync(async () => result = await action(row.Item.Id)))
        {
            await RunAsync(RefreshListAsync, result);
        }
    }

    private async Task RefreshListAsync()
    {
        var selectedId = Selected?.Item.Id;
        var items = await _transfers.GetListAsync(Filter.Value);
        Transfers.Clear();
        foreach (var item in items)
        {
            Transfers.Add(new TransferRow(item, _timeZone.Format(item.CreatedAtUtc, "dd-MMM-yyyy hh:mm tt")));
        }

        Selected = Transfers.FirstOrDefault(t => t.Item.Id == selectedId);
        if (Selected is null)
        {
            await ShowSelectedAsync();
        }
    }

    private async Task ShowSelectedAsync()
    {
        SelectedLines.Clear();
        CanApproveSelected = CanDispatchSelected = CanReceiveSelected = CanCompleteSelected = CanCancelSelected = false;
        if (Selected is not { } row)
        {
            SelectedSummary = SelectedHistory = null;
            return;
        }

        var details = await _transfers.GetDetailsAsync(row.Item.Id);
        foreach (var line in details.Lines)
        {
            SelectedLines.Add(new TransferLineRow(line));
        }

        var item = details.Summary;
        SelectedSummary = $"{item.Number ?? "Draft"} · {item.From} → {item.To} · {item.StageText} · {Pieces(item.Pieces)}"
            + (item.Received is { } received ? $", {received:N0} received" : string.Empty)
            + (details.Value is { } value ? $" · value {Amounts.Format(value)}" : string.Empty)
            + (details.ShortValue is > 0 ? $" · missing {Amounts.Format(details.ShortValue.Value)}" : string.Empty)
            + (string.IsNullOrWhiteSpace(item.Notes) ? string.Empty : $" · {item.Notes}");
        var history = new List<string> { $"Prepared by {item.CreatedBy}" };
        if (details.ApprovedAtUtc is { } approved)
        {
            history.Add($"approved by {details.ApprovedBy} on {_timeZone.Format(approved, "dd-MMM hh:mm tt")}");
        }

        if (details.DispatchedAtUtc is { } dispatched)
        {
            history.Add($"dispatched by {details.DispatchedBy} on {_timeZone.Format(dispatched, "dd-MMM hh:mm tt")}");
        }

        if (details.ReceivedAtUtc is { } receivedAt)
        {
            history.Add($"received by {details.ReceivedBy} on {_timeZone.Format(receivedAt, "dd-MMM hh:mm tt")}");
        }

        SelectedHistory = string.Join(", ", history) + ".";
        CanApproveSelected = CanApprove && item.IsFromThisBranch && item.Stage == TransferStage.Draft;
        CanDispatchSelected = CanTransfer && item.IsFromThisBranch && item.Stage == TransferStage.Approved;
        CanReceiveSelected = CanTransfer && item.IsToThisBranch && item.Stage == TransferStage.Dispatched;
        CanCompleteSelected = CanApprove && item.Stage == TransferStage.Received;
        CanCancelSelected = CanTransfer && item.IsFromThisBranch && item.Stage is TransferStage.Draft or TransferStage.Approved;
    }

    private static string Pieces(int count) => $"{count:N0} piece{(count == 1 ? string.Empty : "s")}";
}
