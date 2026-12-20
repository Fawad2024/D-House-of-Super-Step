using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Sales;

namespace Apex.SolePOS.Domain.Promotions;

/// <summary>An offer as the till knows it: no database, so a bill can be worked out while the cashier types.</summary>
public sealed record PromotionRule(Guid Id, string Name, PromotionTerms Terms, IReadOnlyList<(PromotionTargetKind Kind, Guid Id)> Targets)
{
    /// <summary>Bills that may still use the offer (null: no limit).</summary>
    public int? UsesLeft { get; init; }

    public bool NeedsCoupon => Terms.Type == PromotionType.Coupon;

    /// <summary>True when the offer is open for this bill: the day, the price list, the customer, the limits and the code. Items are not looked at.</summary>
    public bool IsOpenFor(PromotionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Today >= Terms.StartsOn && context.Today <= Terms.EndsOn
            && UsesLeft is not <= 0
            && !context.LeftOut.Contains(Id)
            && (!NeedsCoupon || context.CouponPromotionId == Id)
            && (Terms.Prices == PromotionPrices.Both || (Terms.Prices == PromotionPrices.Wholesale) == (context.PriceLevel == SalePriceLevel.Wholesale))
            && (!Terms.MembersOnly || context.IsMember)
            && (Terms.CustomerCategory is not { } category || context.Category == category)
            && (Terms.MaxUsesPerCustomer is not { } most || (context.HasCustomer && context.UsesByCustomer.GetValueOrDefault(Id) < most));
    }

    /// <summary>True when the item is one the offer covers.</summary>
    public bool Covers(PromotionItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return PromotionRules.MethodOf(Terms.Type) == PromotionMethod.Set
            ? Parts.Any(p => PromotionRules.Matches(p, item)) && Filters.All(k => k.Any(t => PromotionRules.Matches(t, item)))
            : Targets.GroupBy(t => t.Kind).All(k => k.Any(t => PromotionRules.Matches(t, item)));
    }

    /// <summary>The different things of a set: one of each is needed.</summary>
    internal IEnumerable<(PromotionTargetKind Kind, Guid Id)> Parts =>
        Targets.Where(t => t.Kind is PromotionTargetKind.Article or PromotionTargetKind.Category).OrderBy(t => t.Kind);

    private IEnumerable<IGrouping<PromotionTargetKind, (PromotionTargetKind Kind, Guid Id)>> Filters =>
        Targets.Where(t => t.Kind is not (PromotionTargetKind.Article or PromotionTargetKind.Category)).GroupBy(t => t.Kind);
}

/// <summary>What is known about a bill besides its items.</summary>
public sealed record PromotionContext(DateOnly Today, SalePriceLevel PriceLevel = SalePriceLevel.Retail)
{
    public bool HasCustomer { get; init; }
    public bool IsMember { get; init; }
    public CustomerCategory? Category { get; init; }

    /// <summary>The offer opened by the coupon on the bill.</summary>
    public Guid? CouponPromotionId { get; init; }

    /// <summary>Offers the customer does not want on this bill.</summary>
    public IReadOnlyCollection<Guid> LeftOut { get; init; } = [];
    public IReadOnlyDictionary<Guid, int> UsesByCustomer { get; init; } = new Dictionary<Guid, int>();
}

/// <summary>An item of a bill as the offers see it.</summary>
public sealed record PromotionItem(Guid ProductId, Guid CategoryId, Guid? BrandId, IReadOnlyCollection<Guid> CollectionIds, Guid? ColourId, Guid? SizeId, int Quantity,
    decimal UnitPrice);

/// <summary>What one offer takes off one line of the bill.</summary>
public sealed record LinePromotion(Guid? PromotionId, string Name, int Pieces, decimal Amount)
{
    public Guid? CouponId { get; init; }
}

/// <summary>An offer used on a bill.</summary>
public sealed record AppliedPromotion(PromotionRule Rule, int Pieces, decimal Amount);

/// <summary>The offers of one line.</summary>
/// <param name="MembershipShare">How much of what is left of the line may also get the membership discount (0 to 1).</param>
/// <param name="BelowMinimumApproved">Every offer on the line may sell below the article's lowest price.</param>
public sealed record LineOutcome(IReadOnlyList<LinePromotion> Promotions, decimal MembershipShare, bool BelowMinimumApproved)
{
    public static LineOutcome None { get; } = new([], 1m, false);
    public decimal Amount => Promotions.Sum(p => p.Amount);
}

/// <summary>The offers of a bill: one <see cref="LineOutcome"/> for every item, in order.</summary>
public sealed record PromotionOutcome(IReadOnlyList<LineOutcome> Lines, IReadOnlyList<AppliedPromotion> Applied)
{
    public decimal Total => Applied.Sum(a => a.Amount);
}

/// <summary>
/// Works out the offers of a bill. The rules, in the order they count:
/// <list type="number">
/// <item>Offers are looked at by priority (1 first). With the same priority, the one that saves the customer most comes first.</item>
/// <item>An offer that does not combine takes pieces no other offer has, and no later offer gets those pieces. Offers that
/// combine add up, each on what the earlier ones left.</item>
/// <item>The fewest pieces and the least amount of an offer are counted on the covered items at their full price, so the order
/// of the offers never decides whether one is reached.</item>
/// <item>"Buy one get one", sets and bill offers are shared over all their pieces by value. A piece brought back is
/// therefore worth what was really paid for it, and returning only the paid or only the free piece gains nothing.</item>
/// </list>
/// Percentages are rounded to whole rupees (cash has no paisa).
/// </summary>
public static class PromotionEngine
{
    public static PromotionOutcome Apply(IReadOnlyList<PromotionItem> items, IEnumerable<PromotionRule> rules, PromotionContext context)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(rules);
        var open = rules.Where(r => r.IsOpenFor(context)).ToList();
        if (open.Count == 0 || items.Count == 0)
        {
            return new PromotionOutcome([.. items.Select(_ => LineOutcome.None)], []);
        }

        var pieces = new List<Piece>();
        for (var i = 0; i < items.Count; i++)
        {
            for (var n = 0; n < items[i].Quantity; n++)
            {
                pieces.Add(new Piece(i, items[i].UnitPrice));
            }
        }

        // What each offer would save alone; offers that save nothing are not for this bill.
        var ranked = open.Select(r => (Rule: r, Alone: Work(r, items, pieces, untouched: true).Sum(s => s.Amount))).Where(r => r.Alone > 0)
            .OrderBy(r => r.Rule.Terms.Priority).ThenByDescending(r => r.Alone).ThenBy(r => r.Rule.Id).ToList();
        var applied = new List<AppliedPromotion>();
        var shares = new List<(int Line, PromotionRule Rule, decimal Amount)>();
        foreach (var (rule, _) in ranked)
        {
            var savings = Work(rule, items, pieces, untouched: false);
            if (savings.Count == 0)
            {
                continue;
            }

            foreach (var (piece, amount) in savings)
            {
                piece.Left -= amount;
                piece.Taken = true;
                piece.Closed |= !rule.Terms.Combines;
                piece.NoMembership |= !rule.Terms.WithMembership;
                shares.Add((piece.Line, rule, amount));
            }

            applied.Add(new AppliedPromotion(rule, savings.Count, savings.Sum(s => s.Amount)));
        }

        var byLine = shares.ToLookup(s => s.Line);
        var left = pieces.ToLookup(p => p.Line);
        var lines = new List<LineOutcome>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var offers = byLine[i].GroupBy(s => s.Rule).Select(g => (Rule: g.Key, Pieces: g.Count(), Amount: g.Sum(s => s.Amount))).ToList();
            if (offers.Count == 0)
            {
                lines.Add(LineOutcome.None);
                continue;
            }

            var rest = left[i].Sum(p => p.Left);
            var forMembers = left[i].Where(p => !p.NoMembership).Sum(p => p.Left);
            lines.Add(new LineOutcome([.. offers.Select(o => new LinePromotion(o.Rule.Id, o.Rule.Name, o.Pieces, o.Amount))], rest == 0 ? 0m : forMembers / rest,
                offers.TrueForAll(o => o.Rule.Terms.BelowMinimumApproved)));
        }

        return new PromotionOutcome(lines, applied);
    }

    private sealed class Piece(int line, decimal price)
    {
        public int Line { get; } = line;
        public decimal Price { get; } = price;
        public decimal Left { get; set; } = price;
        public bool Taken { get; set; }
        public bool Closed { get; set; }
        public bool NoMembership { get; set; }
    }

    /// <summary>What the offer takes off which pieces. <paramref name="untouched"/>: as if it were the only offer.</summary>
    private static List<(Piece Piece, decimal Amount)> Work(PromotionRule rule, IReadOnlyList<PromotionItem> items, List<Piece> pieces, bool untouched)
    {
        var terms = rule.Terms;
        var covered = items.Select(rule.Covers).ToArray();
        var matching = pieces.Where(p => covered[p.Line]).ToList();
        if (matching.Count < Math.Max(terms.MinimumQuantity, 1) || matching.Sum(p => p.Price) < terms.MinimumAmount)
        {
            return [];
        }

        decimal Left(Piece p) => untouched ? p.Price : p.Left;
        var free = matching.Where(p => Left(p) > 0 && (untouched || !p.Taken || (terms.Combines && !p.Closed))).ToList();
        var result = new List<(Piece, decimal)>();
        switch (PromotionRules.MethodOf(terms.Type))
        {
            case PromotionMethod.EachPiece:
                result.AddRange(free.Select(p => (p, Off(terms, Left(p)))));
                break;
            case PromotionMethod.CheaperPieces:
                foreach (var group in free.OrderByDescending(Left).Chunk(terms.BuyQuantity + terms.GetQuantity).Where(g => g.Length == terms.BuyQuantity + terms.GetQuantity))
                {
                    Share(group, group.Skip(terms.BuyQuantity).Sum(p => Off(terms, Left(p))));
                }

                break;
            case PromotionMethod.Set:
                // One piece for each part of the set, the dearest that fits; it ends when a part is missing.
                var used = new HashSet<Piece>();
                var queues = rule.Parts.Select(part => new Queue<Piece>(free.Where(p => PromotionRules.Matches(part, items[p.Line])).OrderByDescending(Left))).ToList();
                while (true)
                {
                    var set = new List<Piece>(queues.Count);
                    foreach (var queue in queues)
                    {
                        while (queue.TryDequeue(out var piece))
                        {
                            if (used.Add(piece))
                            {
                                set.Add(piece);
                                break;
                            }
                        }
                    }

                    if (set.Count < queues.Count)
                    {
                        break;
                    }

                    Share(set, Off(terms, set.Sum(Left)));
                }

                break;
            default:
                Share(free, Off(terms, free.Sum(Left)));
                break;
        }

        return [.. result.Where(r => r.Item2 > 0)];

        void Share(IReadOnlyList<Piece> over, decimal amount)
        {
            if (amount > 0)
            {
                var parts = Money.Allocate(amount, [.. over.Select(Left)]);
                result.AddRange(over.Select((p, i) => (p, parts[i])));
            }
        }
    }

    private static decimal Off(PromotionTerms terms, decimal of) =>
        terms.DiscountType == DiscountType.Percentage ? LoyaltyMath.Discount(of, terms.Value) : Math.Min(terms.Value, of);
}

/// <summary>What the kinds of offer mean, and which terms make sense together.</summary>
public static class PromotionRules
{
    public static PromotionMethod MethodOf(PromotionType type) => type switch
    {
        PromotionType.BuyOneGetOne => PromotionMethod.CheaperPieces,
        PromotionType.Bundle => PromotionMethod.Set,
        PromotionType.MinimumBill or PromotionType.Membership or PromotionType.Coupon or PromotionType.Wholesale => PromotionMethod.Bill,
        _ => PromotionMethod.EachPiece,
    };

    /// <summary>What the owner must choose for a kind of offer (null: nothing, it can cover everything).</summary>
    public static PromotionTargetKind? NeededTarget(PromotionType type) => type switch
    {
        PromotionType.Article => PromotionTargetKind.Article,
        PromotionType.Category => PromotionTargetKind.Category,
        PromotionType.Brand => PromotionTargetKind.Brand,
        PromotionType.SizeClearance => PromotionTargetKind.Size,
        PromotionType.ColourClearance => PromotionTargetKind.Colour,
        _ => null,
    };

    internal static bool Matches((PromotionTargetKind Kind, Guid Id) target, PromotionItem item) => target.Kind switch
    {
        PromotionTargetKind.Article => item.ProductId == target.Id,
        PromotionTargetKind.Category => item.CategoryId == target.Id,
        PromotionTargetKind.Brand => item.BrandId == target.Id,
        PromotionTargetKind.Collection => item.CollectionIds.Contains(target.Id),
        PromotionTargetKind.Colour => item.ColourId == target.Id,
        _ => item.SizeId == target.Id,
    };

    /// <summary>The terms with what the kind of offer decides filled in; throws a message for the owner when something is missing.</summary>
    public static PromotionTerms Check(PromotionTerms terms, IReadOnlyCollection<(PromotionTargetKind Kind, Guid Id)> targets)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(targets);
        Common.Check.Defined(terms.Type, "kind of offer");
        Common.Check.Defined(terms.DiscountType, "kind of discount");
        Common.Check.Defined(terms.Prices, "price list");
        terms = terms.Type switch
        {
            PromotionType.Percentage => terms with { DiscountType = DiscountType.Percentage },
            PromotionType.FixedAmount => terms with { DiscountType = DiscountType.FixedAmount },
            PromotionType.BuyOneGetOne => terms with { DiscountType = DiscountType.Percentage },
            PromotionType.Wholesale => terms with { Prices = PromotionPrices.Wholesale },
            _ => terms,
        };
        if (terms.Type != PromotionType.BuyOneGetOne)
        {
            terms = terms with { BuyQuantity = 1, GetQuantity = 1 };
        }

        var percent = terms.DiscountType == DiscountType.Percentage;
        Require(terms.Value > 0, percent ? "Type the discount in percent, for example 20." : "Type the discount in rupees, for example 500.");
        _ = percent ? Common.Check.Percent(terms.Value, "The discount") : Common.Check.PositiveAmount(terms.Value, "The discount");
        if (terms.EndsOn < terms.StartsOn)
        {
            throw new DomainException("The last day cannot be before the first day.");
        }

        Require(terms.BuyQuantity is >= 1 and <= 100 && terms.GetQuantity is >= 1 and <= 100, "Type how many pieces are bought and how many are free (1 to 100).");
        Require(terms.MinimumQuantity is >= 1 and <= 10_000, "The fewest pieces must be 1 or more.");
        Common.Check.Amount(terms.MinimumAmount, "The least amount");
        Require(terms.MaxUses is not <= 0 && terms.MaxUsesPerCustomer is not <= 0, "A limit must be 1 or more. Leave it empty for no limit.");
        Require(terms.Priority is >= 1 and <= Promotion.MaxPriority, $"The priority is a number from 1 (first) to {Promotion.MaxPriority}.");
        if (terms.CustomerCategory is { } category)
        {
            Common.Check.Defined(category, "customer category");
        }

        if (NeededTarget(terms.Type) is { } needed)
        {
            Require(targets.Any(t => t.Kind == needed), needed switch
            {
                PromotionTargetKind.Article => "Choose the articles of the offer.",
                PromotionTargetKind.Category => "Choose the categories of the offer.",
                PromotionTargetKind.Brand => "Choose the brands of the offer.",
                PromotionTargetKind.Size => "Choose the sizes to clear.",
                _ => "Choose the colours to clear.",
            });
        }

        switch (terms.Type)
        {
            case PromotionType.BuyTwo:
                Require(terms.MinimumQuantity >= 2, "Type how many pieces must be bought together (2 or more).");
                break;
            case PromotionType.Bundle:
                Require(targets.Count(t => t.Kind is PromotionTargetKind.Article or PromotionTargetKind.Category) >= 2,
                    "Choose at least two articles or categories that are bought together.");
                break;
            case PromotionType.MinimumBill:
                Require(terms.MinimumAmount > 0, "Type the bill amount the offer starts at.");
                break;
            case PromotionType.Membership:
                Require(terms.MembersOnly || terms.CustomerCategory is not null, "Choose who gets the offer: members, or a kind of customer.");
                break;
        }

        return terms;
    }

    private static void Require(bool isRight, string message)
    {
        if (!isRight)
        {
            throw new DomainException(message);
        }
    }
}
