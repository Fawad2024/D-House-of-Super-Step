# Hardware compatibility guide

Which computer and which devices D House of Super Steps POS works with, and **what was really tried**. No device is
needed: articles are found by typing the article number, and receipts can stay on the screen or be saved as PDF.

## Computer

| | Minimum | Recommended |
|---|---|---|
| Windows | 64-bit Windows 10 (version 1809 or later) or Windows 11 | Windows 11, up to date |
| Processor | Intel Core i3 or similar | Core i5 or better |
| Memory | 4 GB | 8 GB |
| Disk | 2 GB free, and room for backups | SSD with 20 GB free |
| Screen | 1366 × 768 at 100 % or 125 % | 1920 × 1080 |
| Internet | Not needed | Only for WhatsApp, e-mail and update checks |

.NET does not have to be installed: it is part of the program. 32-bit Windows, Windows on ARM, tablets with Android or iPads
and Apple computers are not supported.

**Screen scaling.** The window needs 1000 × 540 points. A 1366 × 768 laptop therefore works at 100 % and 125 %, but not at
150 % (Settings › System › Display in Windows). A 1920 × 1080 screen works at 100 %, 125 %, 150 % and 175 %.

## Devices

"Tried in tests" means with images, files or a simulated device on the development PC. "Tried with the real device" is
filled in at the shop, with [the acceptance checklist](CUSTOMER_ACCEPTANCE_CHECKLIST.md).

| Device | What works | What to look for when buying | Tried in tests | Tried with the real device |
|---|---|---|---|---|
| Keyboard and mouse | Everything | Any | ✅ as simulated key presses and clicks | ⬜ |
| Receipt printer | 58 mm and 80 mm rolls | A **Windows driver** from the maker; USB is simplest; automatic cutter | ✅ as pictures and PDF | ⬜ |
| A4 / A5 printer | Invoices, reports, label sheets | Any printer that prints from Windows | ✅ as pictures and PDF | ⬜ |
| Barcode scanner (optional) | Works as a keyboard | USB, "keyboard" (HID) mode, sends **Enter** after the code; reads Code 128, EAN, UPC (QR if QR labels are used) | ✅ as typed keys | ⬜ |
| Cash drawer (optional) | Opened through the receipt printer | RJ11/RJ12 drawer plugged into the receipt printer; printer understands ESC/POS | ✅ the commands only | ⬜ |
| Label printer (optional) | 50 × 25 to 70 × 50 mm and own sizes | A Windows driver; 203 dpi or better (300 dpi for small labels) | ✅ as pictures | ⬜ |
| Second screen (optional) | Customer display | Any monitor, Windows set to "Extend" | ✅ in a window | ⬜ |
| Touchscreen (optional) | Works like a mouse | Any Windows touchscreen | ⬜ | ⬜ |
| UPS | Recommended | Enough for ten minutes | not applicable | not applicable |

## Not supported

- Printers on a serial port, or without a Windows driver
- Pole displays (serial, two lines)
- Scanners in serial (COM) mode; most can be switched to keyboard mode with a code from their manual
- Card machines connected to the program: the card is taken on the bank's machine and recorded by hand
- Printer languages for labels (ZPL, TSPL, EPL); labels go through the Windows driver

## Setting up a device

1. Install the maker's Windows driver and print Windows' own test page first.
2. In the program open **Settings › Devices**, choose the printer, and press its test button.
3. Print one receipt with the logo. The logo is a black square on rolls: if it looks grey or striped, lower the speed or
   raise the darkness in the printer's driver.
4. Scanner: open *Scan test* and scan one label. If nothing appears after the code, switch on "send Enter" in the scanner.
5. Drawer: try the three opening commands one after the other until it opens.

If a device fails, the sale is still saved. Reprint the receipt later from *Sales history*.

## Several counters

A shop server is only needed for more than one counter: a PC with 8 GB memory or more, an SSD, a wired network, a fixed address
and PostgreSQL. This way of working has not been tried on real server hardware yet
(see the [production readiness report](PRODUCTION_READINESS.md)).
