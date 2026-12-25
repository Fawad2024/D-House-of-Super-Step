using System.Globalization;
using System.Xml.Linq;

namespace Apex.SolePOS.UnitTests.Desktop;

/// <summary>
/// Checks the colour themes of the desktop app (Themes/Colors.*.xaml) without loading WPF: the specified brand colours
/// are used exactly, both themes define the same keys, and text is readable (WCAG 2.1 AA contrast).
/// </summary>
public sealed class ThemeColorTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static TheoryData<string> Themes => ["Colors.Light.xaml", "Colors.Dark.xaml"];

    /// <summary>Text drawn on a background: needs 4.5:1.</summary>
    private static readonly (string Text, string Background)[] TextPairs =
    [
        ("App.Text", "App.Background"), ("App.Text", "App.Surface"), ("App.Text", "App.SurfaceAlt"), ("App.Text", "App.SurfaceHover"),
        ("App.Text", "Grid.AlternateRow"), ("App.Text", "Status.InfoSubtle"),
        ("App.TextMuted", "App.Background"), ("App.TextMuted", "App.Surface"), ("App.TextMuted", "App.SurfaceAlt"),
        ("App.TextOnPrimary", "Brand.Primary"), ("App.TextOnPrimary", "Brand.PrimaryHover"), ("App.TextOnPrimary", "Brand.PrimaryPressed"),
        ("Brand.PrimaryText", "App.Surface"), ("Brand.PrimaryText", "App.Background"),
        ("Brand.AccentText", "Brand.AccentSubtle"), ("Brand.AccentText", "App.Surface"),
        ("Sidebar.Text", "Sidebar.Background"), ("Sidebar.Text", "Sidebar.Hover"), ("Sidebar.Text", "Sidebar.Selected"),
        ("Sidebar.TextMuted", "Sidebar.Background"),
        ("Brand.LogoText", "Brand.LogoBackground"), ("Brand.LogoTextMuted", "Brand.LogoBackground"),
        ("Status.ErrorText", "Status.ErrorSubtle"), ("Status.ErrorText", "App.Surface"),
        ("Status.WarningText", "Status.WarningSubtle"), ("Status.WarningText", "App.Surface"), ("Status.WarningText", "App.SurfaceAlt"),
        ("Status.SuccessText", "Status.SuccessSubtle"),
    ];

    /// <summary>Borders and focus indicators: need 3:1.</summary>
    private static readonly (string Foreground, string Background)[] NonTextPairs =
    [
        ("App.BorderStrong", "App.Surface"), ("App.Focus", "App.Surface"), ("App.Focus", "App.Background"),
        ("Sidebar.Accent", "Sidebar.Background"), ("Chart.Bar", "App.Surface"), ("Chart.Second", "App.Surface"),
    ];

    [Fact]
    public void Light_theme_uses_the_specified_brand_colours_exactly()
    {
        var light = Load("Colors.Light.xaml");
        Assert.Equal("#103C30", light["Brand.Primary"]);
        Assert.Equal("#092A22", light["Brand.PrimaryDark"]);
        Assert.Equal("#CE9673", light["Brand.Accent"]);
        Assert.Equal("#F8F6F0", light["App.Background"]);
        Assert.Equal("#FFFFFF", light["App.Surface"]);
        Assert.Equal("#252A28", light["App.Text"]);
        Assert.Equal("#16803C", light["Status.Success"]);
        Assert.Equal("#D97706", light["Status.Warning"]);
        Assert.Equal("#DC2626", light["Status.Error"]);
    }

    [Fact]
    public void Both_themes_define_the_same_keys()
    {
        Assert.Equal(Load("Colors.Light.xaml").Keys.Order(StringComparer.Ordinal), Load("Colors.Dark.xaml").Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void Text_meets_wcag_aa_contrast(string theme)
    {
        var colours = Load(theme);
        var failures = TextPairs
            .Select(p => (p.Text, p.Background, Ratio: ContrastRatio(colours[p.Text], colours[p.Background])))
            .Where(p => p.Ratio < 4.5)
            .Select(p => $"{p.Text} on {p.Background}: {p.Ratio:0.00}")
            .ToList();
        Assert.True(failures.Count == 0, string.Join("; ", failures));

        // Destructive buttons draw white text on Status.ErrorFill.
        Assert.True(ContrastRatio("#FFFFFF", colours["Status.ErrorFill"]) >= 4.5);
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void Borders_and_focus_indicators_meet_non_text_contrast(string theme)
    {
        var colours = Load(theme);
        Assert.All(NonTextPairs, p => Assert.True(ContrastRatio(colours[p.Foreground], colours[p.Background]) >= 3.0,
            $"{p.Foreground} on {p.Background}"));
    }

    /// <summary>The brand's green is a background. As a text colour it cannot be read in the dark theme (use Brand.PrimaryText).</summary>
    [Fact]
    public void No_text_is_written_in_the_background_green()
    {
        var found = Directory.EnumerateFiles(RepositoryFiles.Path("src", "Apex.SolePOS.Desktop", "Views"), "*.xaml", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(RepositoryFiles.Path("src", "Apex.SolePOS.Desktop", "Themes"), "*.xaml"))
            .Where(f => XDocument.Load(f).Descendants().Any(e =>
                (string?)e.Attribute("Foreground") == "{DynamicResource Brand.Primary}"
                || ((string?)e.Attribute("Property") == "Foreground" && (string?)e.Attribute("Value") == "{DynamicResource Brand.Primary}")))
            .Select(Path.GetFileName).ToList();
        Assert.Empty(found);
    }

    [Fact]
    public void Contrast_ratio_matches_known_values()
    {
        Assert.Equal(21.0, ContrastRatio("#000000", "#FFFFFF"), 2);
        Assert.Equal(1.0, ContrastRatio("#103C30", "#103C30"), 2);
    }

    private static Dictionary<string, string> Load(string file)
    {
        var document = XDocument.Load(RepositoryFiles.Path("src", "Apex.SolePOS.Desktop", "Themes", file));
        return document.Root!.Elements()
            .Where(e => e.Name.LocalName == "SolidColorBrush")
            .ToDictionary(e => (string)e.Attribute(X + "Key")!, e => ((string)e.Attribute("Color")!).ToUpperInvariant(), StringComparer.Ordinal);
    }

    private static double ContrastRatio(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string hex)
    {
        var rgb = hex.TrimStart('#');
        rgb = rgb[^6..]; // ignore an alpha prefix
        double Channel(int index)
        {
            var c = int.Parse(rgb.AsSpan(index * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(0)) + (0.7152 * Channel(1)) + (0.0722 * Channel(2));
    }
}
