using System.Collections.ObjectModel;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Network;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Domain.Identity;
using Apex.SolePOS.Desktop.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record CounterRow(CounterItem Item)
{
    public string Name => Item.Name;
    public string Code => Item.Code;
    public string Branch => Item.Branch;
    public string Computer => Item.Computer ?? "No computer";
    public string State => Item.IsActive ? "On" : "Switched off";
    public override string ToString() => $"{Item.Name} ({Item.Code})";
}

public sealed record ComputerRow(ComputerItem Item, string LastSeen)
{
    public string Name => Item.IsThisComputer ? $"{Item.Name} (this computer)" : Item.Name;
    public string Counter => Item.Counter ?? "No counter";
    public string Branch => Item.Branch;
    public string State => !Item.IsActive ? "Switched off" : Item.HasKey ? "Registered" : "On";
}

/// <summary>
/// Counters and Computers: the shop's billing counters and the computers that use them. In network mode each counter
/// computer is registered here once (it then proves itself to the server with its own key); a computer that is lost
/// or replaced is switched off so it can no longer work as a counter.
/// </summary>
public sealed partial class CountersViewModel(ITerminalService terminals, CurrentSession session, DisplayTimeZone timeZone, DesktopDeployment deployment,
    DialogService dialogs) : PageViewModel
{
    public override string Title => "Counters and Computers";
    public override string Subtitle => "Billing counters and the computers that use them. Each counter is used by one computer at a time.";

    public bool CanManage => session.HasPermission(Permissions.SettingsManage);
    public string ConnectionText => deployment.IsNetwork
        ? $"This computer works with the shop server at {deployment.Settings.ServerAddress}. Sales, stock and accounts are kept on the server."
        : "This computer works on its own: its data is kept on this computer. To use several counters, install the shop server (see the deployment guide).";

    public ObservableCollection<CounterRow> Counters { get; } = [];
    public ObservableCollection<ComputerRow> Computers { get; } = [];
    public ObservableCollection<CounterRow> CounterChoices { get; } = [];

    [ObservableProperty] private string _thisComputerText = string.Empty;
    [ObservableProperty] private bool _isThisComputerRegistered;
    [ObservableProperty] private CounterRow? _selectedCounter;
    [ObservableProperty] private ComputerRow? _selectedComputer;
    [ObservableProperty] private CounterRow? _counterForComputer;
    [ObservableProperty] private string _newCounterName = string.Empty;
    [ObservableProperty] private string _renameText = string.Empty;

    private CountersOverview? _overview;

    public override Task LoadAsync() => ReloadAsync(null);

    partial void OnSelectedCounterChanged(CounterRow? value) => RenameText = value?.Name ?? string.Empty;

    partial void OnSelectedComputerChanged(ComputerRow? value) =>
        CounterForComputer = value?.Item.CounterId is { } id ? CounterChoices.FirstOrDefault(c => c.Item.Id == id) : null;

    private async Task ReloadAsync(string? message)
    {
        var counterId = SelectedCounter?.Item.Id;
        var computerId = SelectedComputer?.Item.Id;
        if (!await RunAsync(async () => _overview = await terminals.GetOverviewAsync(), message))
        {
            return;
        }

        var overview = _overview!;
        Counters.Clear();
        CounterChoices.Clear();
        foreach (var counter in overview.Counters)
        {
            Counters.Add(new CounterRow(counter));
            if (counter.IsActive)
            {
                CounterChoices.Add(new CounterRow(counter));
            }
        }

        Computers.Clear();
        foreach (var computer in overview.Computers)
        {
            Computers.Add(new ComputerRow(computer, computer.LastSeenAtUtc is { } seen ? timeZone.Format(seen, "dd-MMM-yyyy hh:mm tt") : "—"));
        }

        IsThisComputerRegistered = overview.ThisComputerCounter is not null;
        ThisComputerText = overview.ThisComputerCounter is { } name
            ? $"This computer ({overview.ThisComputer}) is {name}."
            : $"This computer ({overview.ThisComputer}) is not a counter yet. Choose a counter in the list and press \"Use this computer for the counter\".";
        SelectedCounter = Counters.FirstOrDefault(c => c.Item.Id == counterId) ?? Counters.FirstOrDefault();
        SelectedComputer = Computers.FirstOrDefault(c => c.Item.Id == computerId) ?? Computers.FirstOrDefault();
    }

    [RelayCommand]
    private async Task AddCounterAsync()
    {
        if (_overview is not { Branches.Count: > 0 } overview)
        {
            return;
        }

        if (await RunAsync(() => terminals.AddCounterAsync(overview.Branches[0].Id, NewCounterName)))
        {
            NewCounterName = string.Empty;
            await ReloadAsync("The counter was added. Register the computer that will use it.");
        }
    }

    [RelayCommand]
    private async Task RenameCounterAsync()
    {
        if (SelectedCounter is { } counter && await RunAsync(() => terminals.RenameCounterAsync(counter.Item.Id, RenameText)))
        {
            await ReloadAsync("The counter was renamed.");
        }
    }

    [RelayCommand]
    private async Task SwitchCounterAsync()
    {
        if (SelectedCounter is not { } counter)
        {
            return;
        }

        var on = !counter.Item.IsActive;
        if (!on && !dialogs.Confirm($"Switch off {counter.Name}?", "No shift can be opened on it and no computer can use it until it is switched on again.", "Switch off"))
        {
            return;
        }

        if (await RunAsync(() => terminals.SetCounterActiveAsync(counter.Item.Id, on)))
        {
            await ReloadAsync(on ? $"{counter.Name} is switched on." : $"{counter.Name} is switched off.");
        }
    }

    [RelayCommand]
    private async Task RegisterThisComputerAsync()
    {
        if (SelectedCounter is not { } counter)
        {
            ErrorMessage = "Choose the counter this computer is for.";
            return;
        }

        if (!dialogs.Confirm($"Use this computer for {counter.Name}?",
                $"Do this on the computer at {counter.Name}. If another computer was {counter.Name} before, it no longer is.", "Use this computer"))
        {
            return;
        }

        TerminalRegistration? registration = null;
        if (await RunAsync(async () => registration = await terminals.RegisterThisComputerAsync(counter.Item.Id)))
        {
            await ReloadAsync($"This computer is now {registration!.Counter}.");
        }
    }

    [RelayCommand]
    private async Task AssignComputerAsync()
    {
        if (SelectedComputer is not { } computer)
        {
            return;
        }

        var counter = CounterForComputer;
        if (await RunAsync(() => terminals.AssignComputerAsync(computer.Item.Id, counter?.Item.BranchId ?? computer.Item.BranchId, counter?.Item.Id)))
        {
            await ReloadAsync(counter is null ? $"{computer.Item.Name} is no longer a counter." : $"{computer.Item.Name} is now {counter.Name}.");
        }
    }

    [RelayCommand]
    private async Task SwitchComputerAsync()
    {
        if (SelectedComputer is not { } computer)
        {
            return;
        }

        var on = !computer.Item.IsActive;
        if (!on && !dialogs.Confirm($"Switch off {computer.Item.Name}?",
                "Use this for a computer that is lost, sold or replaced. Anyone signed in on it is signed out, and it can no longer work as a counter. " +
                "To use it again, switch it on and register it again from that computer.", "Switch off", destructive: true))
        {
            return;
        }

        if (await RunAsync(() => terminals.SetComputerActiveAsync(computer.Item.Id, on)))
        {
            await ReloadAsync(on ? $"{computer.Item.Name} is switched on. Register it again from that computer." : $"{computer.Item.Name} is switched off.");
        }
    }
}
