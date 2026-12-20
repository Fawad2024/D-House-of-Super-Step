using Apex.SolePOS.Application.Promotions;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>The Promotions page: the shop's offers and coupons, the seasonal collections, and how well the offers worked.</summary>
public sealed partial class PromotionsViewModel(OffersViewModel offers, CollectionsViewModel collections, PromotionReportsViewModel reports) : PageViewModel
{
    public const int OffersTab = 0;
    public const int CollectionsTab = 1;
    public const int ReportsTab = 2;

    public override string Title => "Promotions";
    public override string Subtitle => "Offers, coupons and seasonal collections";
    public override bool HasUnsavedChanges => Offers.HasUnsavedChanges || Collections.HasUnsavedChanges;

    public OffersViewModel Offers { get; } = offers;
    public CollectionsViewModel Collections { get; } = collections;
    public PromotionReportsViewModel Reports { get; } = reports;

    [ObservableProperty] private int _selectedTab;

    partial void OnSelectedTabChanged(int value) => _ = LoadAsync();

    public override Task LoadAsync() => SelectedTab switch
    {
        CollectionsTab => Collections.LoadAsync(),
        ReportsTab => Reports.LoadAsync(),
        _ => Offers.LoadAsync(),
    };

    internal static string StateText(PromotionState state) => state switch
    {
        PromotionState.Running => "Running",
        PromotionState.Planned => "Planned",
        PromotionState.Ended => "Ended",
        PromotionState.UsedUp => "Used up",
        _ => "Switched off",
    };
}
