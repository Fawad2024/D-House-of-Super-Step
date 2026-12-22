using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Domain.Sales;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Tax;

/// <summary>The shop's tax rules (settings › Tax); none of them is a rate: rates belong to the tax groups.</summary>
public sealed record TaxSettings(TaxRounding Rounding, DiscountTaxTreatment Discounts)
{
    public static TaxSettings Default { get; } = new(TaxRounding.PerLine, DiscountTaxTreatment.AfterDiscount);

    public SaleTaxPolicy Policy => new(Rounding, Discounts);

    public string? Check() =>
        !Enum.IsDefined(Rounding) ? "Choose how the tax is rounded."
        : !Enum.IsDefined(Discounts) ? "Choose how discounts are treated for tax."
        : null;

    internal static readonly string[] Keys = [AppSettingKeys.TaxRounding, AppSettingKeys.TaxDiscounts];

    internal static TaxSettings Read(IReadOnlyDictionary<string, string> values) => new(
        AppSettingsStore.ParseEnum(values, AppSettingKeys.TaxRounding, TaxRounding.PerLine),
        AppSettingsStore.ParseEnum(values, AppSettingKeys.TaxDiscounts, DiscountTaxTreatment.AfterDiscount));
}

/// <summary>A tax group as the till uses it: its rate on each day.</summary>
internal sealed record TaxGroup(Guid Id, string Name, decimal FirstRate, bool PricesIncludeTax, bool IsExempt, bool IsActive, IReadOnlyList<(DateOnly From, decimal Rate)> Rates)
{
    /// <summary>The rate in force on <paramref name="day"/>: the latest change on or before it, else the group's first rate.</summary>
    public decimal RateOn(DateOnly day)
    {
        var rate = FirstRate;
        foreach (var (from, value) in Rates)
        {
            if (from > day)
            {
                break;
            }

            rate = value;
        }

        return IsExempt ? 0m : rate;
    }
}

/// <summary>
/// Everything needed to work out the sales tax of items on a day: whether the shop charges sales tax at all (only when it
/// is registered for sales tax), its rules, and its tax groups with their dated rates. Read once per bill.
/// </summary>
internal sealed class TaxTable
{
    private readonly Dictionary<Guid, TaxGroup> _groups;

    public TaxTable(bool chargesTax, TaxSettings settings, IEnumerable<TaxGroup> groups)
    {
        ChargesTax = chargesTax;
        Settings = settings;
        _groups = groups.ToDictionary(g => g.Id);
    }

    /// <summary>True only for a business registered for sales tax (with an STRN): others never charge sales tax.</summary>
    public bool ChargesTax { get; }

    public TaxSettings Settings { get; }

    public SaleTaxPolicy Policy => Settings.Policy;

    /// <summary>The tax of an item of group <paramref name="groupId"/> sold on <paramref name="day"/>.</summary>
    public LineTax For(Guid? groupId, DateOnly day)
    {
        if (!ChargesTax || groupId is not { } id || !_groups.TryGetValue(id, out var group) || !group.IsActive)
        {
            return LineTax.None;
        }

        return group.IsExempt ? new LineTax(group.Id, 0m, true, true) : new LineTax(group.Id, group.RateOn(day), group.PricesIncludeTax, false);
    }

    public static async Task<TaxTable> LoadAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var status = await db.Organizations.AsNoTracking().Select(o => o.TaxStatus).FirstOrDefaultAsync(cancellationToken);
        var settings = TaxSettings.Read(await AppSettingsStore.ReadAsync(db, TaxSettings.Keys, cancellationToken));
        var groups = await db.TaxCategories.AsNoTracking()
            .Select(t => new { t.Id, t.Name, t.RatePercent, t.PricesIncludeTax, t.IsExempt, t.IsActive }).ToListAsync(cancellationToken);
        var rates = (await db.TaxCategoryRates.AsNoTracking().Select(r => new { r.TaxCategoryId, r.EffectiveFrom, r.RatePercent }).ToListAsync(cancellationToken))
            .GroupBy(r => r.TaxCategoryId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<(DateOnly, decimal)>)[.. g.OrderBy(r => r.EffectiveFrom).Select(r => (r.EffectiveFrom, r.RatePercent))]);
        return new TaxTable(status == TaxRegistrationStatus.SalesTax, settings,
            groups.Select(g => new TaxGroup(g.Id, g.Name, g.RatePercent, g.PricesIncludeTax, g.IsExempt, g.IsActive, rates.GetValueOrDefault(g.Id) ?? [])));
    }
}
