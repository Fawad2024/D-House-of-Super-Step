using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Domain.Catalog;

/// <summary>Top-level product group (Ladies' shoes, Gents' shoes, Bags, Accessories).</summary>
public sealed class Category : NamedMasterEntity
{
    private Category()
    {
    }

    public Category(Guid organizationId, string name, int sortOrder = 0)
        : base(organizationId, name)
    {
        SortOrder = sortOrder;
    }

    public int SortOrder { get; private set; }

    /// <summary>Bags, socks, polish… rather than footwear: the accounts keep their cost of sales apart.</summary>
    public bool IsAccessory { get; private set; }

    public void SetSortOrder(int sortOrder) => SortOrder = sortOrder;

    public void SetAccessory(bool isAccessory) => IsAccessory = isAccessory;
}

/// <summary>A group within a category (Ladies' shoes → Sandals, Heels, Khussa).</summary>
public sealed class SubCategory : SoftDeletableEntity
{
    private SubCategory()
    {
        Name = string.Empty;
        NormalizedName = string.Empty;
    }

    public SubCategory(Guid categoryId, string name)
        : this()
    {
        CategoryId = Check.Id(categoryId, "category");
        Rename(name);
        IsActive = true;
    }

    public Guid CategoryId { get; private set; }
    public string Name { get; private set; }
    public string NormalizedName { get; private set; }
    public bool IsActive { get; private set; }

    public void Rename(string name)
    {
        Name = Check.Required(name, NamedMasterEntity.NameMaxLength, "Sub-category name");
        NormalizedName = Check.NormalizeKey(Name);
    }

    public void SetActive(bool active) => IsActive = active;
}

public sealed class Brand : NamedMasterEntity
{
    private Brand()
    {
    }

    public Brand(Guid organizationId, string name)
        : base(organizationId, name)
    {
    }
}

/// <summary>Upper material (leather, synthetic, suede…).</summary>
public sealed class Material : NamedMasterEntity
{
    private Material()
    {
    }

    public Material(Guid organizationId, string name)
        : base(organizationId, name)
    {
    }
}

/// <summary>A design collection (for example "Bridal 2026").</summary>
public sealed class Collection : NamedMasterEntity
{
    private Collection()
    {
    }

    public Collection(Guid organizationId, string name)
        : base(organizationId, name)
    {
    }
}

/// <summary>A selling season (Summer 2026, Eid collection) with optional dates.</summary>
public sealed class Season : NamedMasterEntity
{
    private Season()
    {
    }

    public Season(Guid organizationId, string name, DateOnly? startsOn = null, DateOnly? endsOn = null)
        : base(organizationId, name)
    {
        SetDates(startsOn, endsOn);
    }

    public DateOnly? StartsOn { get; private set; }
    public DateOnly? EndsOn { get; private set; }

    public void SetDates(DateOnly? startsOn, DateOnly? endsOn)
    {
        if (startsOn is { } start)
        {
            Check.EndNotBeforeStart(start, endsOn, "A season");
        }

        StartsOn = startsOn;
        EndsOn = endsOn;
    }
}

/// <summary>A colour with a short code used in SKUs (BLK, TAN, MRN).</summary>
public sealed class Colour : NamedMasterEntity
{
    public const int CodeMaxLength = 10;

    private Colour()
    {
        Code = string.Empty;
    }

    public Colour(Guid organizationId, string name, string code)
        : base(organizationId, name)
    {
        Code = string.Empty;
        SetCode(code);
    }

    public string Code { get; private set; }

    public void SetCode(string code) => Code = Check.NormalizeKey(Check.Required(code, CodeMaxLength, "Colour code"));
}

/// <summary>The size scale a size belongs to.</summary>
public enum SizeSystem
{
    EU = 0,
    UK = 1,
    US = 2,
    Kids = 3,
    Custom = 4,
    FreeSize = 5,
}

/// <summary>A size scale (EU, UK, US, Kids, Custom or Free Size); its sizes are shared by all articles that use it.</summary>
public sealed class SizeGroup : NamedMasterEntity
{
    private SizeGroup()
    {
    }

    public SizeGroup(Guid organizationId, string name, SizeSystem system = SizeSystem.EU)
        : base(organizationId, name)
    {
        System = Check.Defined(system, "size system");
    }

    public SizeSystem System { get; private set; }
}

/// <summary>One size in a size group: label as printed ("40", "7.5", "UK 8"), SKU code and sort order.</summary>
public sealed class Size : SoftDeletableEntity
{
    public const int LabelMaxLength = 20;
    public const int CodeMaxLength = 10;

    private Size()
    {
        Label = string.Empty;
        NormalizedLabel = string.Empty;
        Code = string.Empty;
    }

    public Size(Guid sizeGroupId, string label, int sortOrder, string? code = null)
        : this()
    {
        SizeGroupId = Check.Id(sizeGroupId, "size group");
        Label = Check.Required(label, LabelMaxLength, "Size");
        NormalizedLabel = Check.NormalizeKey(Label);
        Code = Check.NormalizeKey(Check.Required(code ?? Label, CodeMaxLength, "Size code"));
        SortOrder = sortOrder;
        IsActive = true;
    }

    public Guid SizeGroupId { get; private set; }
    public string Label { get; private set; }
    public string NormalizedLabel { get; private set; }
    public string Code { get; private set; }
    public int SortOrder { get; private set; }
    public bool IsActive { get; private set; }

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>
/// A sales-tax group of products (for example "Standard rate" or "Exempt"). Its rate can change over time: the rate in
/// force on a day comes from <see cref="TaxCategoryRate"/> rows (<see cref="RatePercent"/> is the rate before any of them).
/// There is no built-in rate: the shop enters the rates its accountant confirms.
/// </summary>
public sealed class TaxCategory : NamedMasterEntity
{
    private TaxCategory()
    {
    }

    public TaxCategory(Guid organizationId, string name, decimal ratePercent, bool pricesIncludeTax, bool isExempt = false)
        : base(organizationId, name)
    {
        Change(pricesIncludeTax, isExempt);
        RatePercent = isExempt ? 0m : Check.Percent(ratePercent, "Tax rate");
    }

    /// <summary>The first rate of the group (before any dated change), percentage, e.g. 18.0000.</summary>
    public decimal RatePercent { get; private set; }

    /// <summary>True when selling prices already include this tax; false when the tax is added on top of the price.</summary>
    public bool PricesIncludeTax { get; private set; }

    /// <summary>Exempt from sales tax: no tax is charged, and its sales are reported apart as exempt.</summary>
    public bool IsExempt { get; private set; }

    public void Change(bool pricesIncludeTax, bool isExempt)
    {
        PricesIncludeTax = pricesIncludeTax;
        IsExempt = isExempt;
    }
}

/// <summary>A rate of a tax group from a day on (until a later row). Written once and never changed: a new rate is a new row.</summary>
public sealed class TaxCategoryRate : Entity, IAppendOnly
{
    private TaxCategoryRate()
    {
    }

    public TaxCategoryRate(Guid taxCategoryId, decimal ratePercent, DateOnly effectiveFrom, Guid? createdByUserId, DateTime createdAtUtc)
    {
        TaxCategoryId = Check.Id(taxCategoryId, "tax group");
        RatePercent = Check.Percent(ratePercent, "Tax rate");
        EffectiveFrom = effectiveFrom;
        CreatedByUserId = Check.OptionalId(createdByUserId);
        CreatedAtUtc = createdAtUtc;
    }

    public Guid TaxCategoryId { get; private set; }
    public decimal RatePercent { get; private set; }

    /// <summary>The first business day (Pakistan time) the rate applies to.</summary>
    public DateOnly EffectiveFrom { get; private set; }

    public Guid? CreatedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
}
