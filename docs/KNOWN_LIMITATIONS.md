# Known limitations

What the program does not do, or does with a limit, in version 1.0.0. Nothing here loses data or makes a figure wrong.
Faults that stop a release are not here but in the [production readiness report](PRODUCTION_READINESS.md).

## Windows and screen

- The setup file has **no code signature**. Windows SmartScreen may warn about an unknown publisher; compare the checksum first.
- A 1366 × 768 screen works at 100 % and 125 % scaling, not at 150 %. At 125 % a few long words on Settings, Expenses and
  Barcodes are cut a little; everything can be reached.
- Touchscreens work as a mouse. The program has no on-screen keyboard of its own (Windows has one).

## Large shops

Measured with 10,000 articles, 100,000 sizes and colours and one million sale lines ([test results](TESTING.md)):

- Finding an article and saving a sale stay quick. The owner's dashboard needs some seconds, its charts for a whole year
  about half a minute, and stock reports over every size about five to fifteen seconds.
- The first start after an update can take some minutes in such a shop: the program makes a safety copy and prepares its indexes.
- A backup of such a shop takes about ten minutes. It runs beside the till, which stays usable.
- Print and PDF take up to 2,000 rows of a report; longer ones go to Excel or CSV (up to 20,000 rows).

## Selling and money

- Card, Easypaisa, JazzCash and Raast payments are taken on the bank's machine or app and **recorded by hand**. So are card refunds.
- Returns of goods sold before the program was used have no invoice; bring such pieces in with a stock adjustment.
- Gift cards are not a way to refund. A return does not give a used coupon back.
- An offer runs for whole days, not for hours.
- A supplier's or an expense bill entered wrongly is corrected with a reversing entry; nothing posted can be changed or deleted.
- A posted supplier payment has no "reverse" button; it is corrected with a further entry. An expense bill is paid in one payment.
- Freight entered after the goods were received goes to *Purchase price differences*, not into the cost of the goods.

## Accounts and tax

- The shop's accountant has **not yet** confirmed the assumptions ([accounting rules](ACCOUNTING_RULES.md), section 9).
- Depreciation and income tax are entered by hand. Income tax, EOBI and social security are not worked out for salaries.
- Further tax, withholding tax and provincial service tax are not calculated.
- No FBR connection is included. The FBR module stays off until a connection is written from FBR's own documents and tested.

## Language, messages and printing

- Urdu covers menus, page titles, the till's totals, the customer display and receipts. Forms, messages and reports are English.
- WhatsApp opens with the message ready; a person sends it. A PDF is attached by hand. Delivery is never reported.
- E-mail needs a server that offers port 587; port 465 is not supported.
- PDF files are pictures of the paper: their text cannot be searched.
- Receipts and labels go through the printer's Windows driver. See the [hardware guide](HARDWARE_COMPATIBILITY.md).
- The shop's logo file has 300 × 300 points. A larger original would print sharper on A4.

## Backup, updates and security

- "Cloud" backup means a folder that OneDrive, Google Drive or Dropbox copies; the program itself uploads nothing.
- A backup made on a new computer can be restored only after the short first-time setup.
- Updates are installed from a file: no internet address is set for this shop.
- A Windows administrator of the computer can replace the data files. The program records and protects; it is not tamper-proof.

## Several counters and branches

- Counters need the shop server all the time; there is no selling without it.
- Restoring a server backup is done by hand on the server ([backup and recovery guide](RECOVERY.md)).
- Printer names are shared by all counters: give the printers the same name in Windows.
- More than one branch is prepared in the database, but there is no screen to add one and no exchange of data between shops.
