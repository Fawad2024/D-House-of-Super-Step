using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Windows.Media;
using Apex.SolePOS.Application.Catalog;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Desktop.Services;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Common;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Apex.SolePOS.Desktop.ViewModels;

/// <summary>Amounts typed by staff ("4,500", "Rs 4500.50") and shown back ("Rs 4,500").</summary>
public static class Amounts
{
    public static string Format(decimal amount) => Application.Sales.TillMath.Rs(amount);

    public static string Format(decimal? amount) => amount is { } value ? Format(value) : string.Empty;

    /// <summary>Text for an input box: plain digits without the currency.</summary>
    public static string Edit(decimal? amount) =>
        amount is { } value ? value.ToString(value == decimal.Truncate(value) ? "0" : "0.00", CultureInfo.InvariantCulture) : string.Empty;

    public static bool TryParse(string? text, out decimal amount)
    {
        amount = 0;
        var cleaned = (text ?? string.Empty).Replace("PKR", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("Rs.", string.Empty, StringComparison.OrdinalIgnoreCase).Replace("Rs", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(",", string.Empty, StringComparison.Ordinal).Trim();
        return cleaned.Length > 0 && decimal.TryParse(cleaned, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out amount);
    }

    public static ValidationResult? Required(string? value, ValidationContext context) =>
        TryParse(value, out var amount) && amount >= 0 && amount == Money.Round(amount)
            ? ValidationResult.Success
            : new ValidationResult("Enter an amount in rupees, e.g. 4500 or 4500.50.");

    public static ValidationResult? Optional(string? value, ValidationContext context) =>
        string.IsNullOrWhiteSpace(value) ? ValidationResult.Success : Required(value, context);

    public static ValidationResult? Pairs(string? value, ValidationContext context) =>
        string.IsNullOrWhiteSpace(value) || (int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= 100_000)
            ? ValidationResult.Success
            : new ValidationResult("Enter a whole number of pairs, e.g. 2.");
}

public sealed record PhotoDraft(PhotoInput Photo, ImageSource? Preview);

/// <summary>
/// The Add Article / Change Article form. The required fields come first (article number, name, category, cost and
/// retail price); everything else is under "More details". A new article also gets its sizes and colours here.
/// </summary>
public sealed partial class ProductFormViewModel : ViewModelBase
{
    private readonly IProductService _products;
    private readonly DialogService _dialogs;
    private string _savedSnapshot = string.Empty;

    public ProductFormViewModel(IProductService products, DialogService dialogs, bool canSeeCost)
    {
        _products = products;
        _dialogs = dialogs;
        CanSeeCost = canSeeCost;
        SelectedSizeSystem = SizeSystems[0];
        Gender = Genders[0];
        _unit = Units[0];
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Colours) or nameof(Sizes) or nameof(Widths) or nameof(HalfSizes) or nameof(SelectedSizeSystem))
            {
                UpdatePlanSummary();
            }
        };
    }

    public event EventHandler<Guid>? Saved;
    public event EventHandler? Cancelled;

    public bool CanSeeCost { get; }
    public Guid? EditingId { get; private set; }
    public bool IsNew => EditingId is null;
    public string Heading => IsNew ? "Add an article" : $"Change article {ArticleNumber}";
    public string SaveText => IsNew ? "Save article" : "Save changes";

    public ObservableCollection<NamedOption> Categories { get; } = [];
    public ObservableCollection<string> Brands { get; } = [];
    public ObservableCollection<string> Suppliers { get; } = [];
    public ObservableCollection<string> Materials { get; } = [];
    public ObservableCollection<string> Seasons { get; } = [];

    /// <summary>"No tax group" first, then the active tax groups.</summary>
    public ObservableCollection<NamedOption> TaxGroups { get; } = [NoTaxGroup];

    public static NamedOption NoTaxGroup { get; } = new(Guid.Empty, "No tax group (no tax)");

    [ObservableProperty]
    private NamedOption _taxGroup = NoTaxGroup;
    public ObservableCollection<string> Collections { get; } = [];
    public ObservableCollection<string> KnownColours { get; } = [];
    public ObservableCollection<PhotoDraft> Photos { get; } = [];

    public IReadOnlyList<Choice<ProductAudience>> Genders { get; } =
    [
        new(ProductAudience.Women, "Ladies"), new(ProductAudience.Men, "Men"), new(ProductAudience.Unisex, "Unisex"),
        new(ProductAudience.Girls, "Girls"), new(ProductAudience.Boys, "Boys"), new(ProductAudience.Kids, "Kids"),
    ];

    public IReadOnlyList<Choice<SizeSystem>> SizeSystems { get; } =
    [
        new(SizeSystem.EU, "EU (36, 37, 38…)"), new(SizeSystem.UK, "UK (3, 4, 5…)"), new(SizeSystem.US, "US (5, 6, 7…)"),
        new(SizeSystem.Kids, "Kids (C8, 10K…)"), new(SizeSystem.Custom, "Custom labels"), new(SizeSystem.FreeSize, "Free size (one size)"),
    ];

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Display(Name = "article number")]
    [CustomValidation(typeof(ProductFormViewModel), nameof(ValidateArticle))]
    [NotifyPropertyChangedFor(nameof(Heading))]
    private string _articleNumber = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Enter the product name, e.g. Ladies Formal Heel.")]
    [MaxLength(Product.NameMaxLength, ErrorMessage = "Use at most 150 characters.")]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [Required(ErrorMessage = "Choose a category.")]
    private NamedOption? _category;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(ProductFormViewModel), nameof(ValidateCost))]
    private string _purchaseCost = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(Amounts), nameof(Amounts.Required))]
    private string _retailPrice = string.Empty;

    [ObservableProperty] private bool _showMoreDetails;
    [ObservableProperty] private string? _brand;
    [ObservableProperty] private string? _supplier;
    [ObservableProperty] private string? _supplierReference;
    [ObservableProperty] private string? _material;
    [ObservableProperty] private Choice<ProductAudience> _gender;
    [ObservableProperty] private string? _season;
    [ObservableProperty] private string? _collection;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(Amounts), nameof(Amounts.Optional))]
    private string _wholesalePrice = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(Amounts), nameof(Amounts.Optional))]
    private string _minimumPrice = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(Amounts), nameof(Amounts.Pairs))]
    private string _reorderLevel = string.Empty;

    [ObservableProperty]
    [NotifyDataErrorInfo]
    [CustomValidation(typeof(ProductFormViewModel), nameof(ValidateMaximum))]
    private string _maximumStock = string.Empty;

    [ObservableProperty] private Choice<StockUnit> _unit;

    public IReadOnlyList<Choice<StockUnit>> Units { get; } =
    [
        new(StockUnit.Pair, "Pairs (footwear)"), new(StockUnit.Piece, "Pieces (accessories)"),
    ];

    public static ValidationResult? ValidateMaximum(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(value))
        {
            return ValidationResult.Success;
        }

        if (!int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var maximum) || maximum < 1 || maximum > 100_000)
        {
            return new ValidationResult("Enter a whole number of at least 1, or leave it empty.");
        }

        var form = (ProductFormViewModel)context.ObjectInstance;
        return int.TryParse(form.ReorderLevel?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var low) && maximum <= low
            ? new ValidationResult("Make it higher than the reorder level.")
            : ValidationResult.Success;
    }

    [ObservableProperty] private string? _notes;

    // Sizes and colours (new articles only; later they are added on the article's page).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesSizes))]
    private Choice<SizeSystem> _selectedSizeSystem;

    [ObservableProperty] private string _colours = string.Empty;
    [ObservableProperty] private string _sizes = string.Empty;
    [ObservableProperty] private string _widths = string.Empty;
    [ObservableProperty] private bool _halfSizes;
    [ObservableProperty] private string _planSummary = "One item without size or colour.";
    [ObservableProperty] private bool _planIsValid = true;

    public bool UsesSizes => SelectedSizeSystem.Value != SizeSystem.FreeSize;

    public bool IsDirty => Snapshot() != _savedSnapshot;

    public static ValidationResult? ValidateArticle(string? value, ValidationContext context) =>
        Domain.Catalog.ArticleNumber.Check(value) is { } error ? new ValidationResult(error) : ValidationResult.Success;

    public static ValidationResult? ValidateCost(string? value, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var form = (ProductFormViewModel)context.ObjectInstance;
        return !form.CanSeeCost || (!form.IsNew && string.IsNullOrWhiteSpace(value)) ? ValidationResult.Success : Amounts.Required(value, context);
    }

    public void SetLookups(CatalogLookups lookups)
    {
        ArgumentNullException.ThrowIfNull(lookups);
        var category = Category?.Id;
        Replace(Categories, lookups.Categories);
        Replace(Brands, lookups.Brands);
        Replace(Suppliers, lookups.Suppliers);
        Replace(Materials, lookups.Materials);
        Replace(Seasons, lookups.Seasons);
        var taxGroup = TaxGroup.Id;
        Replace(TaxGroups, [NoTaxGroup, .. lookups.TaxGroups]);
        TaxGroup = TaxGroups.FirstOrDefault(t => t.Id == taxGroup) ?? NoTaxGroup;
        Replace(Collections, lookups.Collections);
        Replace(KnownColours, lookups.Colours);
        Category = Categories.FirstOrDefault(c => c.Id == category);
    }

    /// <summary>Empties the form for a new article.</summary>
    public void StartNew(string? articleNumber = null)
    {
        EditingId = null;
        ArticleNumber = articleNumber?.Trim() ?? string.Empty;
        Name = string.Empty;
        Category = null;
        PurchaseCost = RetailPrice = WholesalePrice = MinimumPrice = ReorderLevel = MaximumStock = string.Empty;
        Unit = Units[0];
        Brand = Supplier = SupplierReference = Material = Season = Collection = Notes = null;
        TaxGroup = NoTaxGroup;
        Gender = Genders[0];
        SelectedSizeSystem = SizeSystems[0];
        Colours = Sizes = Widths = string.Empty;
        HalfSizes = false;
        ShowMoreDetails = false;
        Photos.Clear();
        Finish();
    }

    /// <summary>Fills the form with an existing article.</summary>
    public void StartEdit(ProductDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        EditingId = details.Id;
        ArticleNumber = details.ArticleNumber;
        Name = details.Name;
        Category = Categories.FirstOrDefault(c => c.Id == details.CategoryId);
        if (Category is null)
        {
            // A switched-off category still shows for the article that uses it.
            Categories.Add(new NamedOption(details.CategoryId, details.Category));
            Category = Categories[^1];
        }

        PurchaseCost = Amounts.Edit(details.PurchaseCost);
        RetailPrice = Amounts.Edit(details.RetailPrice);
        WholesalePrice = Amounts.Edit(details.WholesalePrice);
        MinimumPrice = Amounts.Edit(details.MinimumSalePrice);
        ReorderLevel = details.ReorderLevel?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        MaximumStock = details.MaximumStockLevel?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        Unit = Units.FirstOrDefault(u => u.Value == details.Unit) ?? Units[0];
        Brand = details.Brand;
        Supplier = details.Supplier;
        SupplierReference = details.SupplierArticleReference;
        Material = details.Material;
        Season = details.Season;
        Collection = details.Collection;
        TaxGroup = details.TaxCategoryId is { } taxId
            ? TaxGroups.FirstOrDefault(t => t.Id == taxId) ?? AddSwitchedOffGroup(taxId)
            : NoTaxGroup;
        Notes = details.Notes;
        Gender = Genders.FirstOrDefault(g => g.Value == details.Gender) ?? Genders[0];
        ShowMoreDetails = details.Brand is not null || details.Supplier is not null || details.WholesalePrice is not null || details.MinimumSalePrice is not null
                          || details.TaxCategoryId is not null;
        Photos.Clear();
        Finish();
    }

    private void Finish()
    {
        ErrorMessage = null;
        StatusMessage = null;
        ResetValidation();
        OnPropertyChanged(nameof(IsNew));
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(SaveText));
        UpdatePlanSummary();
        _savedSnapshot = Snapshot();
    }

    [RelayCommand]
    private void AddPhotos()
    {
        var files = _dialogs.PickImageFiles("Choose photos of the article");
        foreach (var file in files)
        {
            if (Photos.Count >= ProductImage.MaxPerProduct)
            {
                ErrorMessage = $"An article can have at most {ProductImage.MaxPerProduct} photos.";
                return;
            }

            try
            {
                var photo = ProductPhotos.Prepare(file);
                Photos.Add(new PhotoDraft(photo, ProductPhotos.ToImage(photo.Thumbnail)));
            }
            catch (AppValidationException ex)
            {
                ErrorMessage = ex.Message;
            }
        }
    }

    [RelayCommand]
    private void RemovePhoto(PhotoDraft? photo)
    {
        if (photo is not null)
        {
            Photos.Remove(photo);
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (IsDirty && !_dialogs.Confirm("Discard the changes?", "What you typed in this form will be lost.", "Discard", "Keep editing"))
        {
            return;
        }

        Cancelled?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!ValidateFields())
        {
            if (GetErrors(nameof(WholesalePrice)).Any() || GetErrors(nameof(MinimumPrice)).Any() || GetErrors(nameof(ReorderLevel)).Any()
                || GetErrors(nameof(MaximumStock)).Any())
            {
                ShowMoreDetails = true;
            }

            return;
        }

        if (IsNew && !PlanIsValid)
        {
            ErrorMessage = PlanSummary;
            return;
        }

        var input = BuildInput();
        Guid id = default;
        var ok = await RunAsync(async () =>
        {
            if (EditingId is { } existing)
            {
                await _products.UpdateAsync(existing, input);
                id = existing;
            }
            else
            {
                id = await _products.CreateAsync(input, BuildPlan(), [.. Photos.Select(p => p.Photo)]);
            }
        });
        if (ok)
        {
            _savedSnapshot = Snapshot();
            Saved?.Invoke(this, id);
        }
    }

    private ProductInput BuildInput()
    {
        decimal? Optional(string text) => Amounts.TryParse(text, out var value) ? value : null;
        return new ProductInput(
            ArticleNumber, Name.Trim(), Category!.Id,
            CanSeeCost ? Optional(PurchaseCost) : null,
            Optional(RetailPrice) ?? 0m,
            Brand, Supplier, SupplierReference, Material, Gender.Value, Season, Collection,
            Optional(WholesalePrice), Optional(MinimumPrice),
            int.TryParse(ReorderLevel, NumberStyles.None, CultureInfo.InvariantCulture, out var level) ? level : null,
            Notes,
            int.TryParse(MaximumStock, NumberStyles.None, CultureInfo.InvariantCulture, out var maximum) ? maximum : null,
            Unit.Value)
        {
            ChangesTaxCategory = true,
            TaxCategoryId = TaxGroup.Id == Guid.Empty ? null : TaxGroup.Id,
        };
    }

    /// <summary>A switched-off tax group still shows for the article that uses it.</summary>
    private NamedOption AddSwitchedOffGroup(Guid id)
    {
        var option = new NamedOption(id, "Switched-off tax group (no tax)");
        TaxGroups.Add(option);
        return option;
    }

    private VariantPlan BuildPlan()
    {
        var system = SelectedSizeSystem.Value;
        var colours = SplitNames(Colours);
        var sizes = system == SizeSystem.FreeSize ? [] : SizeLabels.ParseList(Sizes, HalfSizes);
        var widths = SplitNames(Widths);
        return new VariantPlan(system, colours, sizes, widths.Count == 0 ? null : widths);
    }

    internal static IReadOnlyList<string> SplitNames(string? text) =>
        [.. (text ?? string.Empty).Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    private void UpdatePlanSummary()
    {
        try
        {
            var plan = BuildPlan();
            PlanIsValid = plan.Count <= VariantPlan.MaxVariants;
            PlanSummary = !PlanIsValid
                ? $"That makes {plan.Count} items; at most {VariantPlan.MaxVariants} can be created at once."
                : Describe(plan);
        }
        catch (DomainException ex)
        {
            PlanIsValid = false;
            PlanSummary = ex.Message;
        }
    }

    internal static string Describe(VariantPlan plan)
    {
        var parts = new List<string>();
        if (plan.Colours.Count > 0)
        {
            parts.Add(plan.Colours.Count == 1 ? "1 colour" : $"{plan.Colours.Count} colours");
        }

        if (plan.SizeSystem == SizeSystem.FreeSize)
        {
            parts.Add("free size");
        }
        else if (plan.Sizes.Count > 0)
        {
            parts.Add($"{plan.Sizes.Count} sizes ({string.Join(", ", plan.Sizes.Take(12))}{(plan.Sizes.Count > 12 ? "…" : string.Empty)})");
        }

        if (plan.Widths is { Count: > 0 })
        {
            parts.Add(plan.Widths.Count == 1 ? "1 width" : $"{plan.Widths.Count} widths");
        }

        var count = plan.Count;
        return parts.Count == 0
            ? "One item without size or colour."
            : $"{count} {(count == 1 ? "item" : "items")}: {string.Join(" × ", parts)}. Each gets its own code (SKU) automatically.";
    }

    private string Snapshot() => string.Join('\u001f', ArticleNumber, Name, Category?.Id, PurchaseCost, RetailPrice, Brand, Supplier, SupplierReference,
        Material, Gender.Value, Season, Collection, WholesalePrice, MinimumPrice, ReorderLevel, MaximumStock, Unit.Value, TaxGroup.Id, Notes, SelectedSizeSystem.Value, Colours, Sizes, Widths,
        HalfSizes, Photos.Count);

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}
