using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Customers;
using Apex.SolePOS.Domain.Promotions;
using Apex.SolePOS.Domain.Sales;

namespace Apex.SolePOS.UnitTests.Domain;

/// <summary>Every kind of offer, its conditions, and what happens when offers overlap.</summary>
public sealed class PromotionEngineTests
{
    private static readonly DateOnly Today = new(2026, 12, 20);
    private static readonly Guid Sandals = Guid.CreateVersion7(), Heels = Guid.CreateVersion7(), Stylo = Guid.CreateVersion7(), Eid = Guid.CreateVersion7(), Black = Guid.CreateVersion7(),
        Size36 = Guid.CreateVersion7(), Shoe = Guid.CreateVersion7(), Bag = Guid.CreateVersion7();

    private static PromotionItem Item(decimal price, int quantity = 1, Guid? product = null, Guid? category = null, Guid? colour = null, Guid? size = null, Guid? brand = null, params Guid[] collections) =>
        new(product ?? Guid.CreateVersion7(), category ?? Heels, brand, collections, colour, size, quantity, price);

    private static PromotionTerms Terms(PromotionType type, decimal value, DiscountType unit = DiscountType.Percentage) => new(type, unit, value, Today, Today);

    private static PromotionRule Rule(string name, PromotionTerms terms, params (PromotionTargetKind, Guid)[] targets) =>
        new(Guid.CreateVersion7(), name, PromotionRules.Check(terms, targets), targets);

    private static PromotionOutcome Apply(IReadOnlyList<PromotionItem> items, params PromotionRule[] rules) => PromotionEngine.Apply(items, rules, new PromotionContext(Today));

    private static decimal[] Amounts(PromotionOutcome outcome)
    {
        Assert.Equal(outcome.Total, outcome.Lines.Sum(l => l.Amount));
        return [.. outcome.Lines.Select(l => l.Amount)];
    }

    [Fact]
    public void Percentage_and_fixed_discounts_count_for_every_piece()
    {
        Assert.Equal([900m, 1_000m], Amounts(Apply([Item(4_500m), Item(2_500m, 2)], Rule("Sale", Terms(PromotionType.Percentage, 20)))));
        Assert.Equal([500m, 1_000m, 300m], Amounts(Apply([Item(4_500m), Item(2_500m, 2), Item(300m)], Rule("Rs 500 off", Terms(PromotionType.FixedAmount, 500))))); // never below zero
    }

    [Fact]
    public void Offers_for_articles_categories_brands_colours_sizes_and_collections_cover_only_those()
    {
        PromotionItem[] items =
        [
            Item(1_000m, product: Shoe), Item(1_000m, category: Sandals), Item(1_000m, brand: Stylo), Item(1_000m, colour: Black), Item(1_000m, size: Size36), Item(1_000m, collections: Eid),
            Item(1_000m, category: Sandals, colour: Black),
        ];
        Assert.Equal([100m, 0m, 0m, 0m, 0m, 0m, 0m], Amounts(Apply(items, Rule("Article", Terms(PromotionType.Article, 10), (PromotionTargetKind.Article, Shoe)))));
        Assert.Equal([0m, 100m, 0m, 0m, 0m, 0m, 100m], Amounts(Apply(items, Rule("Category", Terms(PromotionType.Category, 10), (PromotionTargetKind.Category, Sandals)))));
        Assert.Equal([0m, 0m, 100m, 0m, 0m, 0m, 0m], Amounts(Apply(items, Rule("Brand", Terms(PromotionType.Brand, 10), (PromotionTargetKind.Brand, Stylo)))));
        Assert.Equal([0m, 0m, 0m, 100m, 0m, 0m, 100m], Amounts(Apply(items, Rule("Colour", Terms(PromotionType.ColourClearance, 10), (PromotionTargetKind.Colour, Black)))));
        Assert.Equal([0m, 0m, 0m, 0m, 100m, 0m, 0m], Amounts(Apply(items, Rule("Size", Terms(PromotionType.SizeClearance, 10), (PromotionTargetKind.Size, Size36)))));
        Assert.Equal([0m, 0m, 0m, 0m, 0m, 100m, 0m], Amounts(Apply(items, Rule("Eid", Terms(PromotionType.Percentage, 10), (PromotionTargetKind.Collection, Eid)))));

        // Two kinds of target: both must fit. Two of one kind: either.
        Assert.Equal([0m, 0m, 0m, 0m, 0m, 0m, 100m],
            Amounts(Apply(items, Rule("Black sandals", Terms(PromotionType.ColourClearance, 10), (PromotionTargetKind.Colour, Black), (PromotionTargetKind.Category, Sandals)))));
        Assert.Equal([100m, 100m, 100m, 100m, 100m, 100m, 100m],
            Amounts(Apply(items, Rule("Categories", Terms(PromotionType.Category, 10), (PromotionTargetKind.Category, Sandals), (PromotionTargetKind.Category, Heels)))));
    }

    [Fact]
    public void Buy_one_get_one_frees_the_cheaper_piece_and_shares_it_by_value()
    {
        var offer = Rule("Buy 1 get 1", Terms(PromotionType.BuyOneGetOne, 100));
        Assert.Equal([2_000m, 1_000m], Amounts(Apply([Item(6_000m), Item(3_000m)], offer))); // 3,000 free, shared 2:1
        Assert.Equal([0m], Amounts(Apply([Item(6_000m)], offer)));

        // Dearest pieces are grouped first; the fifth piece stays alone at its full price.
        var five = Apply([Item(1_000m, 5)], offer);
        Assert.Equal(2_000m, five.Total);
        Assert.Equal(4, Assert.Single(five.Applied).Pieces);

        Assert.Equal(500m, Apply([Item(1_000m, 3)], Rule("3rd at half", Terms(PromotionType.BuyOneGetOne, 50) with { BuyQuantity = 2 })).Total);
    }

    [Fact]
    public void Buy_two_bundle_and_bill_offers_need_everything_they_ask_for()
    {
        var two = Rule("2 pairs", Terms(PromotionType.BuyTwo, 10) with { MinimumQuantity = 2 });
        Assert.Equal(0m, Apply([Item(4_000m)], two).Total);
        Assert.Equal(600m, Apply([Item(4_000m), Item(2_000m)], two).Total);

        var set = Rule("Shoe and bag", Terms(PromotionType.Bundle, 900, DiscountType.FixedAmount), (PromotionTargetKind.Article, Shoe), (PromotionTargetKind.Article, Bag));
        Assert.Equal(0m, Apply([Item(6_000m, 2, Shoe)], set).Total);
        Assert.Equal([600m, 300m, 0m], Amounts(Apply([Item(6_000m, 2, Shoe), Item(3_000m, 1, Bag), Item(500m)], set))); // one set only
        Assert.Equal(1_800m, Apply([Item(6_000m, 2, Shoe), Item(3_000m, 3, Bag)], set).Total);

        var bill = Rule("Rs 1,000 off 10,000", Terms(PromotionType.MinimumBill, 1_000, DiscountType.FixedAmount) with { MinimumAmount = 10_000 });
        Assert.Equal(0m, Apply([Item(9_999m)], bill).Total);
        Assert.Equal([750m, 250m], Amounts(Apply([Item(7_500m), Item(2_500m)], bill)));
    }

    [Fact]
    public void Days_customers_price_lists_coupons_and_limits_decide_whether_an_offer_is_open()
    {
        PromotionItem[] items = [Item(1_000m)];
        var context = new PromotionContext(Today);
        decimal Total(PromotionRule rule, PromotionContext c) => PromotionEngine.Apply(items, [rule], c).Total;

        var day = Rule("Day", Terms(PromotionType.Percentage, 10));
        Assert.Equal([0m, 100m, 0m], new[] { -1, 0, 1 }.Select(d => Total(day, context with { Today = Today.AddDays(d) })));
        Assert.Equal(0m, Total(day with { UsesLeft = 0 }, context));
        Assert.Equal(0m, Total(day, context with { LeftOut = [day.Id] }));
        Assert.Equal(0m, Total(day, context with { PriceLevel = SalePriceLevel.Wholesale }));

        var wholesale = Rule("Dealers", Terms(PromotionType.Wholesale, 10));
        Assert.Equal((0m, 100m), (Total(wholesale, context), Total(wholesale, context with { PriceLevel = SalePriceLevel.Wholesale })));

        var members = Rule("Members", Terms(PromotionType.Membership, 10) with { MembersOnly = true });
        Assert.Equal((0m, 100m), (Total(members, context with { HasCustomer = true }), Total(members, context with { HasCustomer = true, IsMember = true })));
        var vip = Rule("VIP", Terms(PromotionType.Membership, 10) with { CustomerCategory = CustomerCategory.Vip });
        Assert.Equal((0m, 100m), (Total(vip, context with { Category = CustomerCategory.Regular }), Total(vip, context with { Category = CustomerCategory.Vip })));

        var coupon = Rule("Code", Terms(PromotionType.Coupon, 10));
        Assert.Equal((0m, 100m), (Total(coupon, context), Total(coupon, context with { CouponPromotionId = coupon.Id })));

        // A limit per customer needs to know the customer.
        var once = Rule("Once", Terms(PromotionType.Percentage, 10) with { MaxUsesPerCustomer = 1 });
        Assert.Equal(0m, Total(once, context));
        Assert.Equal(100m, Total(once, context with { HasCustomer = true }));
        Assert.Equal(0m, Total(once, context with { HasCustomer = true, UsesByCustomer = new Dictionary<Guid, int> { [once.Id] = 1 } }));
    }

    [Fact]
    public void Overlapping_offers_do_not_add_up_the_priority_decides_then_the_bigger_saving()
    {
        var ten = Rule("10%", Terms(PromotionType.Percentage, 10));
        var sandals = Rule("Sandals 30%", Terms(PromotionType.Category, 30), (PromotionTargetKind.Category, Sandals));
        PromotionItem[] items = [Item(1_000m, category: Sandals), Item(1_000m)];

        // Same priority: the sandals offer saves 300 and the general one 200 alone, so sandals first; the rest gets 10%.
        var both = Apply(items, ten, sandals);
        Assert.Equal([300m, 100m], Amounts(both));
        Assert.All(both.Lines, l => Assert.Single(l.Promotions));

        // With the first priority the general offer takes everything.
        Assert.Equal([100m, 100m], Amounts(Apply(items, ten with { Terms = ten.Terms with { Priority = 1 } }, sandals)));

        // The order in which the offers are given never matters.
        Assert.Equal(Amounts(Apply(items, sandals, ten)), Amounts(both));
    }

    [Fact]
    public void Offers_that_combine_add_up_on_what_is_left_and_others_stay_alone()
    {
        var combines = Terms(PromotionType.Percentage, 10) with { Combines = true };
        var ten = Rule("10%", combines with { Priority = 1 });
        var five = Rule("Rs 500 off the bill", Terms(PromotionType.MinimumBill, 500, DiscountType.FixedAmount) with { MinimumAmount = 4_500, Combines = true });
        var outcome = Apply([Item(5_000m)], ten, five);
        Assert.Equal(1_000m, outcome.Total); // 500, then 500 off the rest; the 4,500 is counted on the full price
        Assert.Equal(["10%", "Rs 500 off the bill"], outcome.Applied.Select(a => a.Rule.Name));

        var alone = Rule("Alone", Terms(PromotionType.Percentage, 40));
        Assert.Equal(["Alone"], Apply([Item(5_000m)], ten with { Terms = ten.Terms with { Priority = 60 } }, alone).Applied.Select(a => a.Rule.Name));
        Assert.Equal(["10%"], Apply([Item(5_000m)], ten, alone).Applied.Select(a => a.Rule.Name)); // the first one combines, the second does not
    }

    [Fact]
    public void A_free_piece_is_not_given_again_by_another_offer()
    {
        var free = Rule("Buy 1 get 1", Terms(PromotionType.BuyOneGetOne, 100));
        var ten = Rule("10%", Terms(PromotionType.Percentage, 10));
        var outcome = Apply([Item(1_000m, 3)], free, ten);
        Assert.Equal(1_100m, outcome.Total); // one free of two, 10% on the third
        Assert.Equal([(2, 1_000m), (1, 100m)], Assert.Single(outcome.Lines).Promotions.Select(p => (p.Pieces, p.Amount)));
    }

    [Fact]
    public void The_membership_discount_stays_off_pieces_in_an_offer_unless_it_allows_it()
    {
        var sandals = Rule("Sandals", Terms(PromotionType.Category, 20), (PromotionTargetKind.Category, Sandals));
        PromotionItem[] items = [Item(1_000m, category: Sandals), Item(1_000m)];
        Assert.Equal([0m, 1m], Apply(items, sandals).Lines.Select(l => l.MembershipShare));
        Assert.Equal([1m, 1m], Apply(items, sandals with { Terms = sandals.Terms with { WithMembership = true } }).Lines.Select(l => l.MembershipShare));
    }

    [Theory]
    [InlineData(PromotionType.Article, "Choose the articles")]
    [InlineData(PromotionType.Category, "Choose the categories")]
    [InlineData(PromotionType.SizeClearance, "Choose the sizes")]
    [InlineData(PromotionType.ColourClearance, "Choose the colours")]
    [InlineData(PromotionType.Bundle, "at least two")]
    [InlineData(PromotionType.BuyTwo, "bought together")]
    [InlineData(PromotionType.MinimumBill, "bill amount")]
    [InlineData(PromotionType.Membership, "who gets the offer")]
    public void An_offer_that_misses_something_is_refused_in_plain_words(PromotionType type, string expected) =>
        Assert.Contains(expected, Assert.Throws<DomainException>(() => PromotionRules.Check(Terms(type, 10), [])).Message, StringComparison.Ordinal);

    [Fact]
    public void Wrong_values_and_dates_are_refused()
    {
        Assert.Throws<DomainException>(() => PromotionRules.Check(Terms(PromotionType.Percentage, 0), []));
        Assert.Throws<DomainException>(() => PromotionRules.Check(Terms(PromotionType.Percentage, 101), []));
        Assert.Throws<DomainException>(() => PromotionRules.Check(Terms(PromotionType.Percentage, 10) with { EndsOn = Today.AddDays(-1) }, []));
        Assert.Throws<DomainException>(() => PromotionRules.Check(Terms(PromotionType.Percentage, 10) with { MaxUses = 0 }, []));
        Assert.Throws<DomainException>(() => PromotionRules.Check(Terms(PromotionType.Percentage, 10) with { Priority = 0 }, []));
    }

    /// <summary>Whatever the mix of items and offers: nothing goes below zero and the parts add up to the whole.</summary>
    [Fact]
    public void Any_mix_of_offers_stays_within_the_price_and_adds_up()
    {
        var random = new Random(15);
        Guid[] categories = [Sandals, Heels];
        for (var round = 0; round < 300; round++)
        {
            var items = Enumerable.Range(0, random.Next(1, 6)).Select(_ => Item(random.Next(1, 90) * 99.5m, random.Next(1, 5), category: categories[random.Next(2)])).ToList();
            var rules = Enumerable.Range(0, random.Next(1, 6)).Select(i =>
            {
                var type = new[] { PromotionType.Percentage, PromotionType.FixedAmount, PromotionType.BuyOneGetOne, PromotionType.MinimumBill, PromotionType.Category }[random.Next(5)];
                var unit = type == PromotionType.MinimumBill ? DiscountType.FixedAmount : DiscountType.Percentage;
                return Rule($"Offer {i}", Terms(type, random.Next(1, 100), unit) with
                {
                    Combines = random.Next(2) == 0,
                    Priority = random.Next(1, 4),
                    MinimumAmount = type == PromotionType.MinimumBill ? 100 : 0,
                }, type == PromotionType.Category ? [(PromotionTargetKind.Category, Sandals)] : []);
            }).ToArray();
            var outcome = Apply(items, rules);
            Assert.Equal(outcome.Total, outcome.Lines.Sum(l => l.Amount));
            Assert.All(outcome.Lines.Zip(items), p => Assert.InRange(p.First.Amount, 0m, p.Second.Quantity * p.Second.UnitPrice));
            Assert.All(outcome.Lines, l => Assert.InRange(l.MembershipShare, 0m, 1m));
            Assert.All(outcome.Lines.SelectMany(l => l.Promotions), p => Assert.Equal(Money.Round(p.Amount), p.Amount));
        }
    }
}
