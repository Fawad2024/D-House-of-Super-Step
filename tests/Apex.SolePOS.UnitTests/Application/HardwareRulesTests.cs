using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Hardware;
using Apex.SolePOS.Application.Sales;
using Apex.SolePOS.Application.Services;

namespace Apex.SolePOS.UnitTests.Application;

/// <summary>
/// The optional devices without any device: the ESC/POS bytes, telling a scanner from typing, what the customer
/// display says, and the device settings' rules.
/// </summary>
public sealed class HardwareRulesTests
{
    [Fact]
    public void Drawer_commands_are_the_documented_esc_pos_bytes()
    {
        Assert.Equal([0x1B, 0x70, 0x00, 0x19, 0xFA], EscPos.OpenDrawer(CashDrawerCommand.Pin2));
        Assert.Equal([0x1B, 0x70, 0x01, 0x19, 0xFA], EscPos.OpenDrawer(CashDrawerCommand.Pin5));
        Assert.Equal([0x10, 0x14, 0x01, 0x00, 0x05], EscPos.OpenDrawer(CashDrawerCommand.RealTimePulse));
        Assert.Throws<ArgumentOutOfRangeException>(() => EscPos.OpenDrawer((CashDrawerCommand)7));
        Assert.Equal([0x1B, 0x40], EscPos.Initialize);
        Assert.Equal([0x1D, 0x56, 0x42, 0x03], EscPos.FeedAndCut);
    }

    [Fact]
    public void The_esc_pos_test_page_starts_clean_ends_with_a_cut_and_sends_only_plain_text()
    {
        var page = EscPos.TestPage("D House of Super Steps", "21 Dec 2026, 03:15 PM");
        Assert.Equal(EscPos.Initialize, page[..2]);
        Assert.Equal(EscPos.FeedAndCut, page[^4..]);
        var text = System.Text.Encoding.ASCII.GetString(page);
        Assert.Contains("D House of Super Steps", text, StringComparison.Ordinal);
        Assert.Contains("21 Dec 2026, 03:15 PM", text, StringComparison.Ordinal);

        // The printer's code page is unknown: anything outside plain ASCII becomes "?".
        Assert.Equal("Caf? ????"u8.ToArray(), EscPos.Text("Café جوتے"));
    }

    [Fact]
    public void A_fast_burst_ending_with_enter_is_a_scan()
    {
        var detector = new ScanDetector();
        var at = TimeSpan.FromSeconds(10);
        foreach (var c in "8964000123454")
        {
            detector.Push(c, at);
            at += TimeSpan.FromMilliseconds(8);
        }

        var scan = detector.Enter(at);
        Assert.NotNull(scan);
        Assert.Equal("8964000123454", scan.Code);
        Assert.True(scan.AverageGapMs <= 10);
        Assert.Equal(0, detector.Length); // ready for the next scan
    }

    [Theory]
    [InlineData(120, "1056-BLK-38")] // a person typing
    [InlineData(40, "1056-BLK-38")] // a very fast typist: every gap allowed, but the average is too slow for a scanner
    [InlineData(5, "105")] // too short to be a code
    public void Typing_is_not_a_scan(int gapMs, string text)
    {
        var detector = new ScanDetector();
        var last = TimeSpan.FromSeconds(1);
        for (var i = 0; i < text.Length; i++)
        {
            last = TimeSpan.FromSeconds(1) + TimeSpan.FromMilliseconds(gapMs * i);
            detector.Push(text[i], last);
        }

        Assert.Null(detector.Enter(last + TimeSpan.FromMilliseconds(5))); // Enter straight after the last key
    }

    [Fact]
    public void A_pause_starts_a_new_burst_so_keys_typed_before_a_scan_are_left_out()
    {
        var detector = new ScanDetector();
        Assert.True(detector.Push('x', TimeSpan.FromMilliseconds(0)));
        Assert.True(detector.Push('7', TimeSpan.FromMilliseconds(900))); // long pause: the scan starts here
        Assert.False(detector.Push('0', TimeSpan.FromMilliseconds(905)));
        Assert.False(detector.Push('0', TimeSpan.FromMilliseconds(910)));
        Assert.False(detector.Push('1', TimeSpan.FromMilliseconds(915)));
        Assert.Equal("7001", detector.Enter(TimeSpan.FromMilliseconds(925))?.Code);

        // Enter long after the last character is a person pressing Enter.
        detector.Push('7', TimeSpan.FromMilliseconds(2000));
        detector.Push('0', TimeSpan.FromMilliseconds(2005));
        detector.Push('0', TimeSpan.FromMilliseconds(2010));
        detector.Push('1', TimeSpan.FromMilliseconds(2015));
        Assert.Null(detector.Enter(TimeSpan.FromMilliseconds(3000)));
    }

    [Fact]
    public void The_customer_display_shows_the_item_with_size_colour_price_and_running_total()
    {
        var item = CustomerDisplayText.Item("D House of Super Steps", "1056", "Ladies Formal Heel", "38", "Black", null, 2, 3_500m, 3, 9_500m);
        Assert.Equal(CustomerDisplayStage.Item, item.Stage);
        Assert.Equal("D HOUSE OF SUPER STEPS", item.ShopName);
        Assert.Equal("1056", item.ArticleNumber);
        Assert.Equal("Ladies Formal Heel", item.ProductName);
        Assert.Equal("Size 38 · Black", item.SizeAndColour);
        Assert.Equal("2 × Rs 3,500", item.ItemPrice);
        Assert.Equal("3 pieces", item.Pieces);
        Assert.Equal("Rs 9,500", item.RunningTotal);

        var plain = CustomerDisplayText.Item(null, "2001", "Socks", null, null, null, 1, 300m, 1, 300m);
        Assert.Equal(BrandInfo.Current.ShopName.ToUpperInvariant(), plain.ShopName);
        Assert.Null(plain.SizeAndColour);
        Assert.Equal("Rs 300", plain.ItemPrice);
        Assert.Equal("1 piece", plain.Pieces);
        Assert.Equal("Size 9 W", CustomerDisplayText.Item(null, "3", "Sneaker", "9", null, "W", 1, 1m, 1, 1m).SizeAndColour);
    }

    [Fact]
    public void After_the_sale_the_display_shows_the_final_amount_paid_change_and_thanks()
    {
        var cash = CustomerDisplayText.Thanks("Shop", 3_500m, 1_500m, 0m);
        Assert.Equal(CustomerDisplayStage.Thanks, cash.Stage);
        Assert.Equal("Rs 3,500", cash.FinalAmount);
        Assert.Equal("Rs 5,000", cash.Paid);
        Assert.Equal("Rs 1,500", cash.Change);
        Assert.Equal("Thank you for shopping!", cash.Message);

        var exact = CustomerDisplayText.Thanks("Shop", 3_500m, 0m, 0m);
        Assert.Null(exact.Change);
        Assert.Equal("On account", CustomerDisplayText.Thanks("Shop", 3_500m, 0m, 3_500m).Paid);
        Assert.Equal("Rs 1,000 (rest on account)", CustomerDisplayText.Thanks("Shop", 3_500m, 0m, 2_500m).Paid);
        Assert.Equal(CustomerDisplayStage.Welcome, CustomerDisplayText.Idle("Shop").Stage);
    }

    [Fact]
    public void Device_settings_default_to_off_and_check_their_values()
    {
        var none = HardwareSettings.None;
        Assert.Null(none.ReceiptPrinter);
        Assert.Null(none.LabelPrinter);
        Assert.False(none.BarcodeScanner);
        Assert.False(none.CashDrawer);
        Assert.False(none.CustomerDisplay);
        Assert.Equal(CashDrawerCommand.Pin2, none.DrawerCommand);
        Assert.Null(none.Check());

        Assert.Null((none with { CustomerDisplay = true }).Check()); // a display with no second screen is allowed: it stays dark
        Assert.NotNull((none with { DrawerCommand = (CashDrawerCommand)5 }).Check());
        Assert.NotNull((none with { CustomerDisplayScreen = new string('D', HardwareSettings.ScreenNameMaxLength + 1) }).Check());
    }
}
