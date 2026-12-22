using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using Apex.SolePOS.Application.Localization;
using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// The language of the screens: English, or Urdu with a right-to-left layout. Read after sign-in and when the setting
/// changes. Dates and numbers keep English digits and the dd-MMM-yyyy format in both languages.
/// </summary>
public sealed class UiLanguage
{
    /// <summary>The language in use (for markup and pure helpers that have no service at hand).</summary>
    public static UiLanguage Current { get; private set; } = new();

    public UiLanguage() => Current = this;

    public AppLanguage Language { get; private set; } = AppLanguage.English;

    public bool IsUrdu => Language == AppLanguage.Urdu;

    public FlowDirection FlowDirection => IsUrdu ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public event EventHandler? Changed;

    public void Apply(AppLanguage language)
    {
        if (language == Language)
        {
            return;
        }

        Language = language;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The Urdu wording when Urdu is on and a translation exists; otherwise the English text.</summary>
    public string T(string english) => IsUrdu ? UrduText.Translate(english) : english;

    /// <summary>
    /// The culture for the whole program: English (Pakistan), with dates as dd-MMM-yyyy (22-Dec-2026) in date pickers and
    /// everywhere a date is shown without an explicit format.
    /// </summary>
    public static CultureInfo CreateCulture()
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("en-PK").Clone();
        culture.DateTimeFormat.ShortDatePattern = DateFormats.Date;
        culture.DateTimeFormat.LongDatePattern = "dddd, dd MMMM yyyy";
        culture.DateTimeFormat.ShortTimePattern = DateFormats.Time;
        culture.DateTimeFormat.Calendar = new GregorianCalendar();
        return culture;
    }

    public static void ApplyCulture()
    {
        var culture = CreateCulture();
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-PK");
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-PK");
    }
}

/// <summary>A text in the language in use when the screen is built: <c>Text="{svc:Tr Sign out}"</c>.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension(string text) : MarkupExtension
{
    public string Text { get; set; } = text;

    public override object ProvideValue(IServiceProvider serviceProvider) => UiLanguage.Current.T(Text);
}
