using Apex.SolePOS.Domain.Promotions;

namespace Apex.SolePOS.Application.Promotions;

public enum PromotionState
{
    Running = 0,
    Planned = 1,
    Ended = 2,

    /// <summary>Switched off by hand.</summary>
    Off = 3,

    /// <summary>Its limit of bills is reached.</summary>
    UsedUp = 4,
}

/// <summary>An offer in the list, with what it did so far.</summary>
public sealed record PromotionListItem(Guid Id, string Name, PromotionTerms Terms, PromotionState State, string Covers, int Bills, decimal Discount)
{
    public string Gives => PromotionText.Gives(Terms);
    public string Needs => PromotionText.Needs(Terms);
}

/// <summary>Something an offer covers, or one that can be chosen for it.</summary>
public sealed record PromotionTargetItem(PromotionTargetKind Kind, Guid Id, string Name);

public sealed record CouponItem(Guid Id, string Code, int? MaxUses, int Bills, bool IsActive)
{
    public bool IsUsedUp => MaxUses is { } most && Bills >= most;
}

/// <summary>A change of an offer, its coupons or a collection, from the audit log.</summary>
public sealed record PromotionChange(DateTime AtUtc, string? By, string What);

/// <summary>An article an offer covers that would sell below its lowest price.</summary>
public sealed record BelowMinimumArticle(string ArticleNumber, string Name, decimal OfferPrice, decimal MinimumPrice);

/// <summary>What an offer covers now.</summary>
/// <param name="BelowMinimum">Empty when the offer price depends on the whole bill and cannot be told for one article.</param>
public sealed record PromotionCoverage(int Articles, IReadOnlyList<BelowMinimumArticle> BelowMinimum);

/// <summary>One offer with everything the Promotions page shows.</summary>
/// <param name="IsUsed">It was used on a sale: what it gives and what it covers can no longer change.</param>
public sealed record PromotionDetails(Guid Id, string Name, string? Notes, PromotionTerms Terms, IReadOnlyList<PromotionTargetItem> Targets, bool IsActive, PromotionState State,
    bool IsUsed, int Bills, decimal Discount, IReadOnlyList<CouponItem> Coupons, PromotionCoverage Coverage, IReadOnlyList<PromotionChange> History);

public sealed record SavePromotionRequest(Guid? Id, string Name, string? Notes, PromotionTerms Terms, IReadOnlyList<(PromotionTargetKind Kind, Guid Id)> Targets);

/// <summary>What the owner can choose for an offer (articles are searched by number or name).</summary>
public sealed record PromotionChoices(IReadOnlyList<PromotionTargetItem> Categories, IReadOnlyList<PromotionTargetItem> Brands, IReadOnlyList<PromotionTargetItem> Collections,
    IReadOnlyList<PromotionTargetItem> Colours, IReadOnlyList<PromotionTargetItem> Sizes);

public sealed record CollectionItem(Guid Id, string Name, bool IsActive, int Articles, string? Offers);

/// <param name="FromDetails">The collection is chosen in the article's own details; it is changed there.</param>
public sealed record CollectionArticleItem(Guid ProductId, string ArticleNumber, string Name, string? Category, decimal Price, bool FromDetails);
