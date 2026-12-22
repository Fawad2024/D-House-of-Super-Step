using System.Collections.ObjectModel;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Security;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Identity;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

public sealed record CategoryRow(CategoryItem Item)
{
    public string Kind => Item.IsAccessory ? "Accessories" : "Footwear";
    public string Status => Item.IsActive ? "Active" : "Switched off";
    public string Count => Item.ProductCount == 1 ? "1 article" : $"{Item.ProductCount:N0} articles";
}

public sealed record BrandRow(BrandItem Item)
{
    public string Status => Item.IsActive ? "Active" : "Switched off";
    public string Count => Item.ProductCount == 1 ? "1 article" : $"{Item.ProductCount:N0} articles";
}

/// <summary>
/// Categories and Brands: the owner (or anyone allowed to manage categories) adds, renames, orders and switches
/// off categories and brands. Switched-off ones stay on existing articles but are not offered for new ones.
/// </summary>
public sealed partial class CategoriesViewModel : PageViewModel
{
    private readonly ICatalogService _catalog;
    private readonly DialogService _dialogs;

    public CategoriesViewModel(ICatalogService catalog, CurrentSession session, DialogService dialogs)
    {
        _catalog = catalog;
        _dialogs = dialogs;
        CanManage = session.HasPermission(Permissions.InventoryManageCategories);
    }

    public override string Title => "Categories and Brands";
    public override string Subtitle => "How articles are grouped. Switch off what you no longer use; articles keep their category.";

    public override bool HasUnsavedChanges => !string.IsNullOrWhiteSpace(NewCategory) || !string.IsNullOrWhiteSpace(NewBrand);

    public bool CanManage { get; }
    public ObservableCollection<CategoryRow> Categories { get; } = [];
    public ObservableCollection<BrandRow> Brands { get; } = [];

    [ObservableProperty] private string _newCategory = string.Empty;
    [ObservableProperty] private string _newBrand = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCategory), nameof(CategoryToggleText), nameof(KindToggleText))]
    private CategoryRow? _selectedCategory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBrand), nameof(BrandToggleText))]
    private BrandRow? _selectedBrand;

    [ObservableProperty] private string _categoryName = string.Empty;
    [ObservableProperty] private string _brandName = string.Empty;

    public bool HasCategory => SelectedCategory is not null;
    public bool HasBrand => SelectedBrand is not null;
    public string CategoryToggleText => SelectedCategory?.Item.IsActive == true ? "Switch off" : "Switch on";
    public string KindToggleText => SelectedCategory?.Item.IsAccessory == true ? "Count as footwear" : "Count as accessories";
    public string BrandToggleText => SelectedBrand?.Item.IsActive == true ? "Switch off" : "Switch on";

    public override Task LoadAsync() => RunAsync(ReloadAsync);

    private async Task ReloadAsync()
    {
        var category = SelectedCategory?.Item.Id;
        var brand = SelectedBrand?.Item.Id;
        Categories.Clear();
        foreach (var item in await _catalog.GetCategoriesAsync())
        {
            Categories.Add(new CategoryRow(item));
        }

        Brands.Clear();
        foreach (var item in await _catalog.GetBrandsAsync())
        {
            Brands.Add(new BrandRow(item));
        }

        SelectedCategory = Categories.FirstOrDefault(c => c.Item.Id == category);
        SelectedBrand = Brands.FirstOrDefault(b => b.Item.Id == brand);
    }

    partial void OnSelectedCategoryChanged(CategoryRow? value) => CategoryName = value?.Item.Name ?? string.Empty;

    partial void OnSelectedBrandChanged(BrandRow? value) => BrandName = value?.Item.Name ?? string.Empty;

    [RelayCommand]
    private async Task AddCategoryAsync()
    {
        var name = NewCategory;
        Guid id = default;
        if (await RunAsync(async () =>
            {
                id = await _catalog.CreateCategoryAsync(name);
                NewCategory = string.Empty;
                await ReloadAsync();
            }, $"Category \"{name.Trim()}\" added."))
        {
            SelectedCategory = Categories.FirstOrDefault(c => c.Item.Id == id);
        }
    }

    [RelayCommand]
    private Task RenameCategoryAsync()
    {
        if (SelectedCategory is not { } row)
        {
            return Task.CompletedTask;
        }

        var name = CategoryName;
        return RunAsync(async () =>
        {
            await _catalog.RenameCategoryAsync(row.Item.Id, name);
            await ReloadAsync();
        }, "The category is renamed.");
    }

    [RelayCommand]
    private async Task ToggleCategoryAsync()
    {
        if (SelectedCategory is not { } row)
        {
            return;
        }

        var active = !row.Item.IsActive;
        if (!active && !_dialogs.Confirm($"Switch off \"{row.Item.Name}\"?",
                "It will not be offered for new articles. Articles that already use it keep it. You can switch it on again later.", "Switch off"))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _catalog.SetCategoryActiveAsync(row.Item.Id, active);
            await ReloadAsync();
        }, active ? "The category is switched on." : "The category is switched off.");
    }

    /// <summary>Decides whether the cost of what is sold is reported as footwear or as accessories.</summary>
    [RelayCommand]
    private Task ToggleKindAsync()
    {
        if (SelectedCategory is not { } row)
        {
            return Task.CompletedTask;
        }

        var accessory = !row.Item.IsAccessory;
        return RunAsync(async () =>
        {
            await _catalog.SetCategoryAccessoryAsync(row.Item.Id, accessory);
            await ReloadAsync();
        }, $"From now on \"{row.Item.Name}\" counts as {(accessory ? "accessories" : "footwear")} in the profit reports.");
    }

    [RelayCommand]
    private Task MoveCategoryUpAsync() => MoveAsync(-1);

    [RelayCommand]
    private Task MoveCategoryDownAsync() => MoveAsync(1);

    private Task MoveAsync(int direction)
    {
        if (SelectedCategory is not { } row)
        {
            return Task.CompletedTask;
        }

        return RunAsync(async () =>
        {
            await _catalog.MoveCategoryAsync(row.Item.Id, direction);
            await ReloadAsync();
        });
    }

    [RelayCommand]
    private async Task AddBrandAsync()
    {
        var name = NewBrand;
        Guid id = default;
        if (await RunAsync(async () =>
            {
                id = await _catalog.CreateBrandAsync(name);
                NewBrand = string.Empty;
                await ReloadAsync();
            }, $"Brand \"{name.Trim()}\" added."))
        {
            SelectedBrand = Brands.FirstOrDefault(b => b.Item.Id == id);
        }
    }

    [RelayCommand]
    private Task RenameBrandAsync()
    {
        if (SelectedBrand is not { } row)
        {
            return Task.CompletedTask;
        }

        var name = BrandName;
        return RunAsync(async () =>
        {
            await _catalog.RenameBrandAsync(row.Item.Id, name);
            await ReloadAsync();
        }, "The brand is renamed.");
    }

    [RelayCommand]
    private async Task ToggleBrandAsync()
    {
        if (SelectedBrand is not { } row)
        {
            return;
        }

        var active = !row.Item.IsActive;
        if (!active && !_dialogs.Confirm($"Switch off \"{row.Item.Name}\"?",
                "It will not be offered for new articles. Articles that already use it keep it.", "Switch off"))
        {
            return;
        }

        await RunAsync(async () =>
        {
            await _catalog.SetBrandActiveAsync(row.Item.Id, active);
            await ReloadAsync();
        }, active ? "The brand is switched on." : "The brand is switched off.");
    }
}
