using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Sales;

namespace Apex.SolePOS.Domain.Promotions;

public enum DiscountType
{
    Percentage = 0,
    FixedAmount = 1,
}

/// <summary>The kinds of offer the owner chooses from. How each is worked out is told by <see cref="PromotionRules.MethodOf"/>.</summary>
public enum PromotionType
{
    /// <summary>A percentage off every item the offer covers.</summary>
    Percentage = 0,

    /// <summary>Rupees off every piece the offer covers.</summary>
    FixedAmount = 1,
    Article = 2,
    Category = 3,
    Brand = 4,
    SizeClearance = 5,
    ColourClearance = 6,

    /// <summary>Buy some, get some free (or cheaper): the cheaper pieces of each group.</summary>
    BuyOneGetOne = 7,

    /// <summary>A discount on the items when at least two (or more) are bought.</summary>
    BuyTwo = 8,

    /// <summary>Different articles (or categories) bought together.</summary>
    Bundle = 9,

    /// <summary>A discount on the bill from a certain amount.</summary>
    MinimumBill = 10,

    /// <summary>For members, or one kind of customer.</summary>
    Membership = 11,

    /// <summary>Only with a code.</summary>
    Coupon = 12,

    /// <summary>For bills at wholesale prices.</summary>
    Wholesale = 13,
}

public enum PromotionMethod
{
    /// <summary>Off each piece.</summary>
    EachPiece,

    /// <summary>Off the cheaper pieces of every complete group.</summary>
    CheaperPieces,

    /// <summary>Off every complete set of different things.</summary>
    Set,

    /// <summary>Once, off everything the offer covers.</summary>
    Bill,
}

/// <summary>Which price list a bill must use for the offer.</summary>
public enum PromotionPrices
{
    Retail = 0,
    Wholesale = 1,
    Both = 2,
}

public enum PromotionTargetKind
{
    Article = 0,
    Category = 1,
    Brand = 2,
    Collection = 3,
    Colour = 4,
    Size = 5,
}

/// <summary>What an offer gives and when, in one piece: the owner's form, checked by <see cref="PromotionRules.Check"/>.</summary>
public sealed record PromotionTerms(PromotionType Type, DiscountType DiscountType, decimal Value, DateOnly StartsOn, DateOnly EndsOn)
{
    /// <summary>Pieces to pay and pieces free (or cheaper) in a "buy one get one" offer.</summary>
    public int BuyQuantity { get; init; } = 1;
    public int GetQuantity { get; init; } = 1;

    /// <summary>The fewest pieces of the covered items on the bill.</summary>
    public int MinimumQuantity { get; init; } = 1;

    /// <summary>The least value of the covered items on the bill, before discounts.</summary>
    public decimal MinimumAmount { get; init; }
    public bool MembersOnly { get; init; }
    public CustomerCategory? CustomerCategory { get; init; }
    public PromotionPrices Prices { get; init; }

    /// <summary>On how many bills the offer can be used in all, and by one customer (null: no limit).</summary>
    public int? MaxUses { get; init; }
    public int? MaxUsesPerCustomer { get; init; }

    /// <summary>1 is looked at first.</summary>
    public int Priority { get; init; } = Promotion.DefaultPriority;

    /// <summary>The same piece may also get other offers that allow it.</summary>
    public bool Combines { get; init; }

    /// <summary>Members still get their level's discount on pieces in this offer.</summary>
    public bool WithMembership { get; init; }

    /// <summary>A manager allowed this offer to sell below the articles' lowest price.</summary>
    public bool BelowMinimumApproved { get; init; }
}

/// <summary>
/// An offer of the shop (for example 20% off all ladies' sandals during Eid) between two dates. Which items it covers is
/// told by its <see cref="Targets"/>: an item must match every kind of target that is filled in. The till finds the offers
/// of a bill by itself; see <see cref="PromotionEngine"/>.
/// </summary>
public sealed class Promotion : SoftDeletableEntity
{
    public const int NameMaxLength = 100;
    public const int NotesMaxLength = 500;
    public const int DefaultPriority = 50;
    public const int MaxPriority = 99;

    private readonly List<PromotionTarget> _targets = [];

    private Promotion()
    {
        Name = string.Empty;
    }

    public Promotion(Guid organizationId, string name, PromotionTerms terms, IReadOnlyCollection<(PromotionTargetKind Kind, Guid Id)> targets)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        Rename(name, null);
        SetTerms(terms, targets);
        IsActive = true;
    }

    public Guid OrganizationId { get; private set; }
    public string Name { get; private set; }
    public string? Notes { get; private set; }
    public PromotionType Type { get; private set; }
    public DiscountType DiscountType { get; private set; }

    /// <summary>Percent (0–100) or a rupee amount, depending on <see cref="DiscountType"/>.</summary>
    public decimal DiscountValue { get; private set; }
    public int BuyQuantity { get; private set; }
    public int GetQuantity { get; private set; }
    public int MinimumQuantity { get; private set; }
    public decimal MinimumAmount { get; private set; }
    public DateOnly StartsOn { get; private set; }
    public DateOnly EndsOn { get; private set; }
    public bool MembersOnly { get; private set; }
    public CustomerCategory? CustomerCategory { get; private set; }
    public PromotionPrices Prices { get; private set; }
    public int? MaxUses { get; private set; }
    public int? MaxUsesPerCustomer { get; private set; }

    /// <summary>Bills that used the offer, counted only to keep <see cref="MaxUses"/>.</summary>
    public int TimesUsed { get; private set; }
    public int Priority { get; private set; }
    public bool Combines { get; private set; }
    public bool WithMembership { get; private set; }
    public bool BelowMinimumApproved { get; private set; }
    public bool IsActive { get; private set; }
    public IReadOnlyList<PromotionTarget> Targets => _targets;

    public PromotionTerms Terms => new(Type, DiscountType, DiscountValue, StartsOn, EndsOn)
    {
        BuyQuantity = BuyQuantity,
        GetQuantity = GetQuantity,
        MinimumQuantity = MinimumQuantity,
        MinimumAmount = MinimumAmount,
        MembersOnly = MembersOnly,
        CustomerCategory = CustomerCategory,
        Prices = Prices,
        MaxUses = MaxUses,
        MaxUsesPerCustomer = MaxUsesPerCustomer,
        Priority = Priority,
        Combines = Combines,
        WithMembership = WithMembership,
        BelowMinimumApproved = BelowMinimumApproved,
    };

    public void Rename(string name, string? notes)
    {
        Name = Check.Required(name, NameMaxLength, "Offer name");
        Notes = Check.Optional(notes, NotesMaxLength, "Notes");
    }

    public void SetTerms(PromotionTerms terms, IReadOnlyCollection<(PromotionTargetKind Kind, Guid Id)> targets)
    {
        var t = PromotionRules.Check(terms, targets);
        if (t.MaxUses is { } most && most < TimesUsed)
        {
            throw new DomainException($"The offer was already used on {TimesUsed} bills. Type a higher limit, or switch the offer off.");
        }

        (Type, DiscountType, DiscountValue, StartsOn, EndsOn) = (t.Type, t.DiscountType, t.Value, t.StartsOn, t.EndsOn);
        (BuyQuantity, GetQuantity, MinimumQuantity, MinimumAmount) = (t.BuyQuantity, t.GetQuantity, t.MinimumQuantity, t.MinimumAmount);
        (MembersOnly, CustomerCategory, Prices, MaxUses, MaxUsesPerCustomer) = (t.MembersOnly, t.CustomerCategory, t.Prices, t.MaxUses, t.MaxUsesPerCustomer);
        (Priority, Combines, WithMembership, BelowMinimumApproved) = (t.Priority, t.Combines, t.WithMembership, t.BelowMinimumApproved);
        _targets.RemoveAll(old => !targets.Contains((old.Kind, old.TargetId)));
        foreach (var (kind, id) in targets.Distinct().Where(n => !_targets.Exists(old => old.Kind == n.Kind && old.TargetId == n.Id)).ToList())
        {
            _targets.Add(new PromotionTarget(Id, kind, id));
        }
    }

    /// <summary>Counts one bill; the row version prevents two tills from using the last remaining use at once.</summary>
    public void Use()
    {
        if (MaxUses is { } max && TimesUsed >= max)
        {
            throw new DomainException($"The offer \"{Name}\" was already used on all {max} bills it was meant for. Check the bill again.");
        }

        TimesUsed++;
    }

    /// <summary>Uses are not counted while there is no limit: when one is set, the bills so far are counted from the sales.</summary>
    public void CountUses(int bills) => TimesUsed = Math.Max(bills, 0);

    public void SetActive(bool active) => IsActive = active;

    public PromotionRule ToRule() => new(Id, Name, Terms, [.. _targets.Select(t => (t.Kind, t.TargetId))])
    {
        UsesLeft = MaxUses - TimesUsed,
    };
}

/// <summary>One thing an offer covers: an article, category, brand, collection, colour or size.</summary>
public sealed class PromotionTarget : Entity
{
    private PromotionTarget()
    {
    }

    internal PromotionTarget(Guid promotionId, PromotionTargetKind kind, Guid targetId)
    {
        PromotionId = promotionId;
        Kind = Check.Defined(kind, "kind");
        TargetId = Check.Id(targetId, "item");
    }

    public Guid PromotionId { get; private set; }
    public PromotionTargetKind Kind { get; private set; }
    public Guid TargetId { get; private set; }
}

/// <summary>A code that opens an offer of the type <see cref="PromotionType.Coupon"/>, with an optional limit of its own.</summary>
public sealed class Coupon : SoftDeletableEntity
{
    public const int CodeMaxLength = 30;
    public const int CodeMinLength = 3;

    private Coupon()
    {
        Code = string.Empty;
        NormalizedCode = string.Empty;
    }

    public Coupon(Guid organizationId, Guid promotionId, string code, int? maxUses)
        : this()
    {
        OrganizationId = Check.Id(organizationId, "organization");
        PromotionId = Check.Id(promotionId, "offer");
        Code = Check.Required(code, CodeMaxLength, "Coupon code").ToUpperInvariant();
        NormalizedCode = Normalize(Code);
        if (NormalizedCode.Length < CodeMinLength)
        {
            throw new DomainException($"A coupon code needs at least {CodeMinLength} letters or digits.");
        }

        MaxUses = maxUses is <= 0 ? throw new DomainException("The usage limit must be at least 1.") : maxUses;
        IsActive = true;
    }

    public Guid OrganizationId { get; private set; }
    public Guid PromotionId { get; private set; }
    public string Code { get; private set; }
    public string NormalizedCode { get; private set; }
    public int? MaxUses { get; private set; }
    public int TimesUsed { get; private set; }
    public bool IsActive { get; private set; }

    /// <summary>The same code however it is typed: "eid-20" and "EID 20".</summary>
    public static string Normalize(string? code) => Catalog.ArticleNumber.Normalize(code ?? string.Empty);

    /// <summary>Counts one use; the row version prevents two tills from using the last remaining use at once.</summary>
    public void Use()
    {
        if (MaxUses is { } max && TimesUsed >= max)
        {
            throw new DomainException($"The coupon {Code} was already used {(max == 1 ? "once" : $"{max} times")} and cannot be used again.");
        }

        TimesUsed++;
    }

    public void SetActive(bool active) => IsActive = active;
}

/// <summary>An article put into a collection on the Promotions page, besides the collection in the article's own details.</summary>
public sealed class CollectionArticle : Entity
{
    private CollectionArticle()
    {
    }

    public CollectionArticle(Guid collectionId, Guid productId)
    {
        CollectionId = Check.Id(collectionId, "collection");
        ProductId = Check.Id(productId, "article");
    }

    public Guid CollectionId { get; private set; }
    public Guid ProductId { get; private set; }
}

/// <summary>The seasonal collections every shop starts with; the owner adds others.</summary>
public static class DefaultCollections
{
    public static IReadOnlyList<string> Names { get; } =
        ["Eid Collection", "Summer Collection", "Winter Collection", "Bridal Collection", "New Arrivals", "Clearance Sale", "Back to School"];
}
