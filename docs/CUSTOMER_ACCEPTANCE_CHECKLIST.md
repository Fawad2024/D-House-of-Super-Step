# Customer acceptance checklist

For the owner of D House of Super Steps, together with the installer from Apex Integrated Services. Do it **on the shop's own
computer, with the shop's own devices**, before the first real sale. Allow about two hours. Tick a line only when you saw it
yourself; write what went wrong next to it.

Use the practice data below and start again with an empty shop afterwards (section 9).

Computer: ______________________  Windows version: ______________  Memory: ______ GB  Program version: __________

## 1. Installation

- [ ] The setup file came directly from Apex Integrated Services, and its checksum equals the one in `SHA256SUMS.txt`
- [ ] The antivirus finds nothing in the setup file and nothing on this computer
- [ ] Setup shows the shop's logo, name and version, and finishes without an error
- [ ] The program opens from the desktop **as a normal Windows user** (not as administrator)
- [ ] The computer was restarted, and the program still opens
- [ ] First-time setup: shop name, address "BA Mall, Airport Road, Quetta", owner's account and backup folder are right
- [ ] The owner's recovery key is written on paper and kept outside the shop

## 2. Articles

- [ ] An article with zeros in front (`00125`) keeps its zeros, and is found by typing it
- [ ] An article with letters (`DH-450A`) is found
- [ ] The same number a second time is refused
- [ ] One article has several colours and sizes, and a photo
- [ ] An article without a barcode can be sold
- [ ] The Excel template, filled with ten of the shop's own articles, is imported after its preview

## 3. The figures

Work this out with the program, on a day without other entries, with an article costing Rs 2,000 and sold at Rs 3,500.

| Step | The program must show | OK |
|---|---|---|
| Buy 100 pairs at Rs 2,000 | Stock 100 pairs, Rs 200,000 | ☐ |
| Sell 10 pairs at Rs 3,500 | Sales 35,000 · cost 20,000 · gross profit 15,000 · 90 pairs, Rs 180,000 | ☐ |
| Expense of Rs 3,000 | Operating profit 12,000 | ☐ |
| One pair comes back, Rs 3,500 refunded | Sales 31,500 · cost 18,000 · gross profit 13,500 · operating profit 10,500 · 91 pairs, Rs 182,000 | ☐ |
| Accounts › check of the books | Every line says OK | ☐ |

- [ ] The shop's accountant read the [accounting rules](ACCOUNTING_RULES.md), section 9, and agrees or has written down changes
- [ ] The tax settings were made or confirmed by the accountant

## 4. At the till

- [ ] A cash sale with change
- [ ] A sale paid partly in cash and partly by card or wallet
- [ ] A discount above the cashier's limit asks for a manager, and works with the manager's sign-in
- [ ] An exchange for another size
- [ ] A return with only part of the bill refunded
- [ ] A damaged pair that comes back is not offered for sale
- [ ] A sale on credit, and the customer's payment later
- [ ] A bill put on hold and taken back
- [ ] The shift is closed; counted money and expected money agree

## 5. The shop's devices

Write "none" where the shop has no such device.

- [ ] Receipt printer: logo, article number and total are readable, the paper is cut. Model: ______________________
- [ ] A4 printer: an invoice and a report. Model: ______________________
- [ ] Barcode scanner: ten scans in a row at the till. Model: ______________________
- [ ] Cash drawer opens with a cash sale. Model: ______________________
- [ ] Shoe box label: right size, barcode is read by the scanner. Model: ______________________
- [ ] Customer display on the second screen
- [ ] Touchscreen: a whole sale without the mouse
- [ ] With the printer switched off, a sale is still saved and can be reprinted later

## 6. People

- [ ] A cashier's account was made. The cashier sees **no** cost and **no** profit
- [ ] The cashier cannot open Users, Accounts or Settings
- [ ] An account that was switched off cannot sign in
- [ ] The last owner's account cannot be switched off
- [ ] Every person has an own account; nobody shares the owner's

## 7. Backup

- [ ] A backup is made to the USB drive or second disk
- [ ] The backup was restored (or on a second computer), and the sales were there
- [ ] The daily backup runs at the chosen time
- [ ] Who keeps the USB drive, and where: ______________________

## 8. Speed on this computer

Use a watch. These are wishes, not promises; tell Apex when one is missed.

| | Wish | Measured |
|---|---|---|
| Program opens after a restart of the computer | under 20 s | ______ s |
| Article number typed until it appears | under 1 s | ______ s |
| "Complete sale" until the next bill can start | under 2 s | ______ s |

## 9. Before the first real sale

- [ ] The practice shop was put aside and first-time setup done again. For this, close the program, rename the folder
      `C:\ProgramData\Apex\SolePOS\Data` to `Data-practice`, and open the program. Do this only **before** the first real sale
- [ ] Opening stock, cash, bank, supplier and customer balances are entered and agree with the shop's own books
- [ ] The staff were shown a sale, a return and closing the shift
- [ ] The support number is known: WhatsApp **0371 2218055**
- [ ] The [known limitations](KNOWN_LIMITATIONS.md) were read

Open points: ______________________________________________________________________________

| | Name | Date | Signature |
|---|---|---|---|
| Owner, D House of Super Steps | | | |
| Apex Integrated Services (Pvt.) Ltd. | | | |
