using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Labels;
using Apex.SolePOS.Domain.Catalog;
using Apex.SolePOS.Domain.Settings;

namespace Apex.SolePOS.UnitTests.Application;

public sealed class LabelSettingsTests
{
    private static LabelItem Item(string? barcode = null, BarcodeKind? kind = null, decimal price = 3_500m) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "1056", "Ladies Formal Heel", "38", "Black", price, "1056-BLK-38", barcode, kind, 4);

    [Fact]
    public void The_default_and_every_common_size_can_be_used_on_a_roll_and_on_a_sheet()
    {
        Assert.Null(LabelSettings.Default.Check());
        Assert.Equal(["50 × 25 mm", "50 × 30 mm", "50 × 40 mm", "60 × 40 mm", "70 × 50 mm"], LabelSettings.Sizes.Select(s => s.Name));
        foreach (var size in LabelSettings.Sizes)
        {
            Assert.Null((LabelSettings.Default with { WidthMm = size.WidthMm, HeightMm = size.HeightMm }).Check());
            Assert.Null((LabelSettings.Default with { WidthMm = size.WidthMm, HeightMm = size.HeightMm, Stock = LabelStock.A4Sheet }).Check());
        }
    }

    [Fact]
    public void Wrong_setups_are_explained()
    {
        var d = LabelSettings.Default;
        Assert.Contains("wide", (d with { WidthMm = 20m }).Check(), StringComparison.Ordinal);
        Assert.Contains("wide", (d with { WidthMm = 50.25m }).Check(), StringComparison.Ordinal);
        Assert.Contains("high", (d with { HeightMm = 101m }).Check(), StringComparison.Ordinal);
        Assert.Contains("margin", (d with { MarginMm = 0m }).Check(), StringComparison.Ordinal);
        Assert.Contains("between", (d with { GapMm = 11m }).Check(), StringComparison.Ordinal);
        Assert.Contains("A4", (d with { SheetMarginMm = 25m }).Check(), StringComparison.Ordinal);
        Assert.Contains("dots", (d with { Dpi = 72 }).Check(), StringComparison.Ordinal);
        var biggest = (d with { WidthMm = 110m, HeightMm = 100m, Stock = LabelStock.A4Sheet, SheetMarginMm = 20m }).Grid(); // the largest label still fits
        Assert.Equal((1, 2), (biggest.Columns, biggest.Rows));
        Assert.Null((d with { WidthMm = 110m, HeightMm = 100m }).Check()); // fine on a roll
        Assert.Null((d with { WidthMm = 62.5m, HeightMm = 29m }).Check()); // a custom size
    }

    [Fact]
    public void An_a4_sheet_holds_as_many_labels_as_fit_centred_on_the_page()
    {
        var sheet = LabelSettings.Default with { Stock = LabelStock.A4Sheet }; // 50 × 30, 2 mm apart, 8 mm sheet margin
        var grid = sheet.Grid();
        Assert.Equal((3, 8, 24), (grid.Columns, grid.Rows, grid.PerSheet));
        Assert.Equal((28m, 21.5m), (grid.LeftMm, grid.TopMm));
        Assert.Equal("50 × 30 mm labels on A4 sheets (3 × 8 = 24 a sheet)", sheet.Describe());
        Assert.Equal("50 × 30 mm labels on a roll", LabelSettings.Default.Describe());

        var big = (sheet with { WidthMm = 70m, HeightMm = 50m, GapMm = 0m }).Grid();
        Assert.Equal((2, 5), (big.Columns, big.Rows));
    }

    [Fact]
    public void Barcode_modules_are_whole_printer_dots()
    {
        var setup = LabelSettings.Default; // 203 dpi
        var symbol = BarcodeSymbols.Create("1056-BLK-38", BarcodeKind.Code128);
        var dots = setup.ModuleDots(symbol.TotalModules, 47m);
        Assert.True(dots >= 2);
        Assert.True(dots * symbol.TotalModules <= 47m / 25.4m * 203m);
        Assert.True(setup.DotsToMm(dots) >= LabelSettings.MinReadableModuleMm);
        Assert.Equal(0, setup.ModuleDots(500, 10m)); // does not fit
        Assert.Equal(2 * dots, (setup with { Dpi = 406 }).ModuleDots(symbol.TotalModules, 47m));
    }

    [Fact]
    public void Prices_are_shown_in_rupees_like_the_shop_writes_them()
    {
        Assert.Equal("PKR 3,500", LabelComposer.Price(3_500m));
        Assert.Equal("PKR 12,999.50", LabelComposer.Price(12_999.5m));
        Assert.Equal("PKR 0", LabelComposer.Price(0m));
    }

    [Fact]
    public void The_label_shows_the_stored_barcode_else_the_sku_and_never_makes_one_up()
    {
        var setup = LabelSettings.Default;
        Assert.Equal("1056-BLK-38", LabelComposer.CodeValue(Item(), setup));
        Assert.Null(LabelComposer.CodeValue(Item(), setup with { SkuAsBarcode = false }));
        Assert.Equal("8964000123454", LabelComposer.CodeValue(Item("8964000123454", BarcodeKind.Ean13), setup with { SkuAsBarcode = false }));
        Assert.Null(LabelComposer.CodeValue(Item("8964000123454", BarcodeKind.Ean13), setup with { Code = LabelCode.None }));

        var ean = LabelComposer.Compose(Item("8964000123454", BarcodeKind.Ean13), setup, "D House of Super Steps");
        Assert.Equal(("D HOUSE OF SUPER STEPS", "1056", "38", "BLACK", "PKR 3,500"), (ean.Shop, ean.Article, ean.Size, ean.Colour, ean.Price));
        Assert.Equal((LabelCode.Barcode, BarcodeKind.Ean13, "8964000123454"), (ean.Code, ean.Symbol!.Kind, ean.CodeValue));
        Assert.Equal("Ladies Formal Heel", ean.Name);

        var sku = LabelComposer.Compose(Item(), setup with { ShowName = false }, "");
        Assert.Equal((BrandInfo.Current.ShopName.ToUpperInvariant(), BarcodeKind.Code128, (string?)null), (sku.Shop, sku.Symbol!.Kind, sku.Name));

        var qr = LabelComposer.Compose(Item(), setup with { Code = LabelCode.QrCode }, "Shop");
        Assert.Equal((LabelCode.QrCode, (BarcodeSymbol?)null), (qr.Code, qr.Symbol));
        Assert.NotNull(qr.Qr);

        var none = LabelComposer.Compose(Item(), setup with { SkuAsBarcode = false }, "Shop");
        Assert.Equal((LabelCode.None, (string?)null), (none.Code, none.CodeValue));
    }

    [Fact]
    public void Saved_settings_are_read_back_and_a_damaged_value_falls_back_to_the_default()
    {
        var values = new Dictionary<string, string>
        {
            [AppSettingKeys.LabelWidth] = "60", [AppSettingKeys.LabelHeight] = "40", [AppSettingKeys.LabelStock] = nameof(LabelStock.A4Sheet),
            [AppSettingKeys.LabelDpi] = "300", [AppSettingKeys.LabelCode] = nameof(LabelCode.QrCode), [AppSettingKeys.LabelShowLogo] = "false",
        };
        var read = Apex.SolePOS.Application.Labels.LabelService.Read(values);
        Assert.Equal((60m, 40m, LabelStock.A4Sheet, 300, LabelCode.QrCode, false, true), (read.WidthMm, read.HeightMm, read.Stock, read.Dpi, read.Code, read.ShowLogo, read.ShowName));

        values[AppSettingKeys.LabelWidth] = "5";
        Assert.Equal(LabelSettings.Default, Apex.SolePOS.Application.Labels.LabelService.Read(values));
        Assert.Equal(LabelSettings.Default, Apex.SolePOS.Application.Labels.LabelService.Read(new Dictionary<string, string>()));
    }
}
