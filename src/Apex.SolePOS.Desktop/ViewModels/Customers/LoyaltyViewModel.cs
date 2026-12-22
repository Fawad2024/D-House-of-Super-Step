using System.Collections.ObjectModel;
using System.Globalization;
using Apex.SolePOS.Application.Accounts;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Customers;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record LevelRow(MembershipLevelItem Item)
{
    public string FromText => Item.MinimumPoints == 0 ? "From the start" : $"{Item.MinimumPoints.ToString("#,##0", CultureInfo.InvariantCulture)} points";
    public string DiscountText => Item.DiscountPercent == 0 ? "None" : $"{Item.DiscountPercent.ToString("0.##", CultureInfo.InvariantCulture)}%";
    public string MultiplierText => Item.PointsMultiplier == 1 ? "Normal" : $"{Item.PointsMultiplier.ToString("0.##", CultureInfo.InvariantCulture)} times";
    public string StateText => Item.IsActive ? "In use" : "Switched off";
}

/// <summary>The Loyalty tab: how points are earned and used, the membership levels, and points that expired.</summary>
public sealed partial class LoyaltyViewModel : AccountsTabViewModel
{
    private readonly ILoyaltyService _loyalty;
    private readonly DialogService _dialogs;
    private LoyaltySettings? _saved;

    public LoyaltyViewModel(ILoyaltyService loyalty, DialogService dialogs, CurrentSession session, DisplayTimeZone timeZone, TimeProvider timeProvider)
        : base(timeZone, timeProvider)
    {
        ArgumentNullException.ThrowIfNull(session);
        _loyalty = loyalty;
        _dialogs = dialogs;
        CanEdit = session.HasPermission(Permissions.CustomersLoyalty);
    }

    public bool CanEdit { get; }

    // ------------------------------------------------------------------ rules

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(Example))]
    private bool _pointsEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(Example))]
    private string _rupeesText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges), nameof(Example))]
    private string _valueText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    private string _minimumText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    private string _monthsText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    private string _vipText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExpire), nameof(OverviewText))]
    private LoyaltyOverview? _overview;

    public override bool HasUnsavedChanges => CanEdit && _saved is { } s
        && (PointsEnabled, RupeesText.Trim(), ValueText.Trim(), MinimumText.Trim(), MonthsText.Trim(), VipText.Trim())
            != (s.PointsEnabled, Plain(s.RupeesPerPoint), Plain(s.PointValue), Plain(s.MinimumRedeem), s.ExpiryMonths is { } m ? Plain(m) : string.Empty, Plain(s.VipDiscountPercent));

    /// <summary>The rules told with a purchase of Rs 5,000.</summary>
    public string Example
    {
        get
        {
            if (!PointsEnabled)
            {
                return "Points are off: nobody earns or uses points. The discounts of levels and VIP customers still count.";
            }

            if (TillMath.Amount(RupeesText) is not { } rupees || rupees <= 0 || TillMath.Amount(ValueText) is not { } value || value <= 0)
            {
                return "Type the amounts to see an example.";
            }

            var points = Math.Floor(5_000m / rupees);
            return $"Example: a member who pays Rs 5,000 gets {points.ToString("#,##0", CultureInfo.InvariantCulture)} points, worth {Amounts.Format(points * value)} on a later purchase.";
        }
    }

    public string OverviewText => Overview is not { } o
        ? string.Empty
        : string.Create(CultureInfo.InvariantCulture, $"{o.Members:#,##0} {(o.Members == 1 ? "member" : "members")} · {o.Points:#,##0} points, worth {Amounts.Format(o.PointsValue)}")
            + (o.ExpiringSoon > 0 ? $" · {o.ExpiringSoon.ToString("#,##0", CultureInfo.InvariantCulture)} expire within a month" : string.Empty);

    public bool CanExpire => CanEdit && Overview is { PointsToExpire: > 0 };

    private static string Plain(decimal number) => number.ToString("0.##", CultureInfo.InvariantCulture);

    protected override async Task ReadAsync()
    {
        var overview = await _loyalty.GetOverviewAsync();
        var levels = await _loyalty.GetLevelsAsync();
        Overview = overview;
        if (!HasUnsavedChanges)
        {
            Show(overview.Settings);
        }

        if (SelectedLevel is null && Levels.Count > 0 && Levels.Select(l => l.Item).SequenceEqual(levels))
        {
            return; // keep what is typed for a new level
        }

        var selected = SelectedLevel?.Item.Id;
        Levels.Clear();
        foreach (var level in levels)
        {
            Levels.Add(new LevelRow(level));
        }

        if (selected is { } id)
        {
            SelectedLevel = Levels.FirstOrDefault(l => l.Item.Id == id);
        }
    }

    private void Show(LoyaltySettings s)
    {
        _saved = s;
        (PointsEnabled, RupeesText, ValueText, MinimumText) = (s.PointsEnabled, Plain(s.RupeesPerPoint), Plain(s.PointValue), Plain(s.MinimumRedeem));
        (MonthsText, VipText) = (s.ExpiryMonths is { } months ? Plain(months) : string.Empty, Plain(s.VipDiscountPercent));
        OnPropertyChanged(nameof(HasUnsavedChanges));
    }

    private static decimal Number(string text, string what) =>
        TillMath.Amount(text.Trim().TrimEnd('%')) ?? throw new AppValidationException($"Type {what} as a number.");

    private static int Whole(string text, string what) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : throw new AppValidationException($"Type {what} as a whole number.");

    [RelayCommand]
    private async Task SaveRulesAsync()
    {
        LoyaltySettings? rules = null;
        if (!await RunAsync(() =>
            {
                rules = new LoyaltySettings(PointsEnabled, Number(RupeesText, "the rupees for one point"), Number(ValueText, "what a point is worth"),
                    Whole(MinimumText, "the fewest points that can be used"), MonthsText.Trim().Length == 0 ? null : Whole(MonthsText, "the months"),
                    VipText.Trim().Length == 0 ? 0m : Number(VipText, "the VIP discount"));
                return rules.Check() is { } error ? throw new AppValidationException(error) : Task.CompletedTask;
            }))
        {
            return;
        }

        if (Overview is { Points: > 0 } o && rules!.PointValue != _saved!.PointValue && !_dialogs.Confirm("Change what a point is worth?",
                $"Members already have {o.Points.ToString("#,##0", CultureInfo.InvariantCulture)} points. They were worth {Amounts.Format(o.PointsValue)} and will be worth {Amounts.Format(o.Points * rules.PointValue)}. The difference is entered in the accounts.",
                "Change it", "Keep it"))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _loyalty.SaveSettingsAsync(rules!);
            Show(rules!);
            await ReadAsync();
        }, "The loyalty rules were saved.");
    }

    [RelayCommand]
    private async Task ExpireAsync()
    {
        var done = (Customers: 0, Points: 0);
        if (await RunAsync(async () =>
            {
                done = await _loyalty.ExpireDueAsync();
                await ReadAsync();
            }))
        {
            StatusMessage = $"{done.Points.ToString("#,##0", CultureInfo.InvariantCulture)} expired points of {done.Customers} {(done.Customers == 1 ? "member" : "members")} were taken off.";
        }
    }

    // ------------------------------------------------------------------ levels

    public ObservableCollection<LevelRow> Levels { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LevelTitle))]
    private LevelRow? _selectedLevel;

    [ObservableProperty] private string _levelName = string.Empty;
    [ObservableProperty] private string _levelPoints = string.Empty;
    [ObservableProperty] private string _levelDiscount = string.Empty;
    [ObservableProperty] private string _levelMultiplier = "1";
    [ObservableProperty] private bool _levelActive = true;

    public string LevelTitle => SelectedLevel is { } row ? $"Change {row.Item.Name}" : "New level";

    partial void OnSelectedLevelChanged(LevelRow? value) => ShowLevel(value?.Item);

    private void ShowLevel(MembershipLevelItem? level) => (LevelName, LevelPoints, LevelDiscount, LevelMultiplier, LevelActive) = level is null
        ? (string.Empty, string.Empty, string.Empty, "1", true)
        : (level.Name, Plain(level.MinimumPoints), Plain(level.DiscountPercent), Plain(level.PointsMultiplier), level.IsActive);

    [RelayCommand]
    private void NewLevel()
    {
        SelectedLevel = null;
        ShowLevel(null);
    }

    [RelayCommand]
    private Task SaveLevelAsync() => RunAsync(async () =>
    {
        await _loyalty.SaveLevelAsync(new SaveLevelRequest(SelectedLevel?.Item.Id, LevelName, LevelPoints.Trim().Length == 0 ? 0 : Whole(LevelPoints, "the points"),
            LevelDiscount.Trim().Length == 0 ? 0m : Number(LevelDiscount, "the discount"), Number(LevelMultiplier, "the points factor"), LevelActive));
        NewLevel();
        await ReadAsync();
    }, "The level was saved.");
}
