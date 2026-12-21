using System.Text;

namespace Apex.SolePOS.Application.Hardware;

/// <summary>
/// Which documented command opens the cash drawer. Drawers plug into the receipt printer's "DK" socket, and printers
/// differ: most use pin 2, some drawers are wired to pin 5, and some printers only react to the real-time pulse.
/// </summary>
public enum CashDrawerCommand
{
    /// <summary>ESC p 0 25 250: pulse on pin 2 (Epson, Xprinter, Black Copper, Sewoo and most others).</summary>
    Pin2 = 0,

    /// <summary>ESC p 1 25 250: pulse on pin 5 (drawers wired to the second connector).</summary>
    Pin5 = 1,

    /// <summary>DLE DC4 1 0 5: real-time pulse on pin 2 (printers that ignore ESC p while busy).</summary>
    RealTimePulse = 2,
}

/// <summary>
/// The few ESC/POS commands the program sends, byte for byte as documented in the Epson ESC/POS command reference.
/// Receipts themselves always print through the Windows printer driver; these commands are optional and only sent
/// when the user switches them on, because not every printer understands them in the same way.
/// </summary>
public static class EscPos
{
    private const byte Esc = 0x1B;
    private const byte Gs = 0x1D;
    private const byte Dle = 0x10;
    private const byte Dc4 = 0x14;
    private const byte Lf = 0x0A;

    /// <summary>ESC @: clears the printer's settings back to its defaults.</summary>
    public static byte[] Initialize => [Esc, 0x40];

    /// <summary>The bytes that open the cash drawer with the chosen command.</summary>
    public static byte[] OpenDrawer(CashDrawerCommand command) => command switch
    {
        // ESC p m t1 t2: m = 0 (pin 2) or 1 (pin 5); on for t1 × 2 ms = 50 ms, off for t2 × 2 ms = 500 ms.
        CashDrawerCommand.Pin2 => [Esc, 0x70, 0x00, 0x19, 0xFA],
        CashDrawerCommand.Pin5 => [Esc, 0x70, 0x01, 0x19, 0xFA],

        // DLE DC4 n m t: n = 1 (pulse), m = 0 (pin 2), t = 5 (5 × 100 ms).
        CashDrawerCommand.RealTimePulse => [Dle, Dc4, 0x01, 0x00, 0x05],
        _ => throw new ArgumentOutOfRangeException(nameof(command), command, "Unknown cash drawer command."),
    };

    /// <summary>GS V 66 3: feeds the paper past the cutter and makes a partial cut.</summary>
    public static byte[] FeedAndCut => [Gs, 0x56, 0x42, 0x03];

    /// <summary>
    /// A short test print in plain ESC/POS: shop name in bold, centred, then the paper is cut. If it prints as
    /// written, the printer understands ESC/POS; if strange characters come out, keep using the Windows driver only.
    /// </summary>
    public static byte[] TestPage(string shopName, string printedAt)
    {
        var bytes = new List<byte>(256);
        bytes.AddRange(Initialize);
        bytes.AddRange([Esc, 0x61, 0x01]); // ESC a 1: centre
        bytes.AddRange([Esc, 0x45, 0x01]); // ESC E 1: bold on
        bytes.AddRange(Text(shopName));
        bytes.Add(Lf);
        bytes.AddRange([Esc, 0x45, 0x00]); // ESC E 0: bold off
        bytes.AddRange(Text("ESC/POS test"));
        bytes.Add(Lf);
        bytes.AddRange(Text(printedAt));
        bytes.Add(Lf);
        bytes.AddRange(Text("If you can read this, the printer"));
        bytes.Add(Lf);
        bytes.AddRange(Text("understands ESC/POS commands."));
        bytes.AddRange([Lf, Lf]);
        bytes.AddRange([Esc, 0x61, 0x00]); // ESC a 0: left
        bytes.AddRange(FeedAndCut);
        return [.. bytes];
    }

    /// <summary>Printable ASCII only: anything else (Urdu, accents, symbols) becomes "?", as the code page is unknown.</summary>
    public static byte[] Text(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            builder.Append(c is >= ' ' and <= '~' ? c : '?');
        }

        return Encoding.ASCII.GetBytes(builder.ToString());
    }
}
