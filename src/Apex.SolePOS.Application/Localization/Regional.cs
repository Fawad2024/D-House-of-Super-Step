using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Receipts;
using Apex.SolePOS.Domain.Common;
using Apex.SolePOS.Domain.Settings;

namespace Apex.SolePOS.Application.Localization;

/// <summary>The language of the screens. Urdu also turns the layout right-to-left.</summary>
public enum AppLanguage
{
    English = 0,
    Urdu = 1,
}

/// <summary>
/// The regional settings. Currency, country, time zone and date format are fixed for Pakistan (D House of Super Steps,
/// BA Mall, Airport Road, Quetta); the language can be English or Urdu.
/// </summary>
public sealed record RegionalSettings(AppLanguage Language)
{
    public const string Currency = "PKR";
    public const string CurrencySymbol = "Rs";
    public const string Country = "Pakistan";
    public const string DateFormat = DateFormats.Date;

    public static RegionalSettings Default { get; } = new(AppLanguage.English);

    public bool IsUrdu => Language == AppLanguage.Urdu;

    internal static RegionalSettings Read(IReadOnlyDictionary<string, string> values) =>
        new(AppSettingsStore.ParseEnum(values, AppSettingKeys.Language, AppLanguage.English));
}

/// <summary>
/// Urdu wording of the menus, page titles, the till, the customer display and receipts. The translation covers those
/// places; other screens, messages and reports stay in English (documented). Numbers, amounts, dates and article
/// numbers are always written in English digits so they read the same on screen, on paper and to FBR.
/// </summary>
public static class UrduText
{
    private static readonly Dictionary<string, string> Words = new(StringComparer.Ordinal)
    {
        // Menu and page titles
        ["Dashboard"] = "ڈیش بورڈ",
        ["New Sale"] = "نئی فروخت",
        ["Point of Sale"] = "فروخت",
        ["Sales History"] = "فروخت کا ریکارڈ",
        ["Returns and Exchanges"] = "واپسی اور تبادلہ",
        ["Cash and Shifts"] = "نقدی اور شفٹ",
        ["Products"] = "مصنوعات",
        ["Categories and Brands"] = "زمرے اور برانڈ",
        ["Stock"] = "اسٹاک",
        ["Inventory"] = "اسٹاک",
        ["Stock Adjustments"] = "اسٹاک میں ردوبدل",
        ["Stock Transfers"] = "اسٹاک کی منتقلی",
        ["Stock Counts"] = "اسٹاک کی گنتی",
        ["Purchases"] = "خریداری",
        ["Suppliers"] = "سپلائر",
        ["Customers"] = "گاہک",
        ["Promotions"] = "پروموشن",
        ["Accounts"] = "حسابات",
        ["Expenses"] = "اخراجات",
        ["Tax and FBR"] = "ٹیکس اور ایف بی آر",
        ["Employees"] = "ملازمین",
        ["Reports"] = "رپورٹیں",
        ["Barcode and Labels"] = "بارکوڈ اور لیبل",
        ["Users and Permissions"] = "صارفین اور اجازتیں",
        ["Audit Logs"] = "آڈٹ لاگ",
        ["Backup and Restore"] = "بیک اپ اور بحالی",
        ["Settings"] = "ترتیبات",
        ["Help and Support"] = "مدد",
        ["Change Password"] = "پاس ورڈ تبدیل کریں",

        // Shell
        ["Simple"] = "سادہ",
        ["Advanced"] = "مکمل",
        ["Change password"] = "پاس ورڈ تبدیل کریں",
        ["Switch theme"] = "تھیم تبدیل کریں",
        ["Lock screen"] = "اسکرین لاک کریں",
        ["Sign out"] = "سائن آؤٹ",
        ["Soon"] = "جلد",

        // Till
        ["Subtotal"] = "ذیلی میزان",
        ["Total"] = "کل",
        ["Sales tax"] = "سیلز ٹیکس",
        ["Sales tax (included)"] = "قیمت میں شامل سیلز ٹیکس",
        ["Sales tax (added)"] = "اضافی سیلز ٹیکس",
        ["Offers"] = "پیشکش",
        ["Discounts"] = "رعایت",

        // Customer display
        ["Welcome"] = "خوش آمدید",
        ["Thank you for shopping!"] = "خریداری کا شکریہ!",
        ["Total so far"] = "اب تک کل",
        ["Amount"] = "رقم",
        ["Paid"] = "ادا شدہ",
        ["Change"] = "بقایا",

        // Receipts
        ["SALE RECEIPT"] = "فروخت کی رسید",
        ["RETURN RECEIPT"] = "واپسی کی رسید",
        ["EXCHANGE RECEIPT"] = "تبادلے کی رسید",
        ["PAYMENT RECEIPT"] = "ادائیگی کی رسید",
        ["Invoice"] = "انوائس",
        ["Receipt"] = "رسید",
        ["Date"] = "تاریخ",
        ["Branch"] = "برانچ",
        ["Cashier"] = "کیشیئر",
        ["Counter"] = "کاؤنٹر",
        ["Customer"] = "گاہک",
        ["FBR invoice"] = "ایف بی آر انوائس",
        ["GRAND TOTAL"] = "کل رقم",
        ["AMOUNT PAID"] = "ادا شدہ رقم",
        ["AMOUNT RECEIVED"] = "وصول شدہ رقم",
        ["Amount received"] = "وصول شدہ رقم",
        ["On the customer's account"] = "گاہک کے کھاتے میں",
        ["Outstanding balance"] = "واجب الادا رقم",
        ["Original invoice"] = "اصل انوائس",
        ["Items returned"] = "واپس شدہ اشیاء",
        ["New items total"] = "نئی اشیاء کا کل",
    };

    /// <summary>The Urdu wording of <paramref name="english"/>, or null when there is none.</summary>
    public static string? Find(string english) => Words.GetValueOrDefault(english);

    /// <summary>Urdu where a translation exists, else the English text.</summary>
    public static string Translate(string english) => Find(english) ?? english;

    /// <summary>
    /// "English · اردو" for papers (receipts) read by customers of either language; English alone when there is no
    /// translation. The Urdu part is marked as right to left (<see cref="RightToLeft"/>) so its brackets and punctuation
    /// stay with it inside an English line. A narrow receipt may wrap the Urdu over two lines, where each line keeps its
    /// own direction, so the Urdu wording has no brackets that could end up on the wrong side.
    /// </summary>
    public static string Both(string english) => Find(english) is { } urdu ? $"{english} · {RightToLeft(urdu)}" : english;

    /// <summary>
    /// Wraps text in the Unicode right-to-left embedding (U+202B … U+202C), so a bracket or "!" at its end is placed
    /// on its Urdu side when the line around it runs left to right.
    /// </summary>
    public static string RightToLeft(string text) => $"\u202B{text}\u202C";

    /// <summary>Every English text that has an Urdu translation (for tests).</summary>
    public static IReadOnlyCollection<string> Translated => Words.Keys;

    /// <summary>
    /// The same receipt with its title and main labels in English and Urdu. Amounts, numbers and dates stay as they
    /// are. Used when the shop uses Urdu; the English receipt is unchanged otherwise.
    /// </summary>
    public static ReceiptDocument Bilingual(ReceiptDocument receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        static ReceiptField Field(ReceiptField field) => Find(field.Label) is null ? field : field with { Label = Both(field.Label) };
        return receipt with
        {
            Title = Both(receipt.Title),
            Details = [.. receipt.Details.Select(Field)],
            Totals = [.. receipt.Totals.Select(Field)],
            Groups = [.. receipt.Groups.Select(g => g with { Totals = [.. g.Totals.Select(Field)] })],
            UrduThanks = receipt.ForCustomer && Find(ReceiptBranding.Thanks) is { } thanks ? RightToLeft(thanks) : null,
        };
    }
}
