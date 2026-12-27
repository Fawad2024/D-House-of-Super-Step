# User Guide — Apex SolePOS

Version 1.0.1. Software support: **Apex Integrated Services (Pvt.) Ltd.**, WhatsApp **0371 2218055**
(+92 371 2218055).

## 1. First start

While the program starts, a small start window appears. The first time the program opens on a computer
it then shows **First-time setup**, eight steps. The left side shows where you are. **Back** goes to the previous
step; nothing is saved until the last step.

1. **Welcome**: the software and developer, and what to have ready (shop contact details, NTN/STRN if registered,
   a password only the owner knows, today's cash, paper and a pen). Press **Get started**.
2. **Installation**: keep **Standalone PC** (one computer runs the shop; the normal choice). Only if the shop has a
   shop server for several counters, press **Connect to the shop server…** (see section 12); the program restarts
   connected to the server, and setup then saves everything on the server.
3. **Business**: enter your shop's name and address; currency
   PKR and time zone Asia/Karachi are fixed. Optionally enter the **shop's own** telephone, WhatsApp and e-mail.
   These are printed for customers. The developer's support number is a separate line. Choose
   the **tax registration status**: the **NTN** is needed when registered, and the **STRN** only when registered
   for sales tax. Optionally write an **exchange policy** and a **receipt footer**, and choose the shop's own
   **logo** (PNG or JPEG, up to 2 MB). Without one, a plain shoe picture is
   shown and printed. All of this can be changed later in **Settings**.
4. **Administrator**: the owner's name, a username (3–32 letters, digits, `.`, `_` or `-`) and a password typed
   twice (at least 8 characters with at least one letter and one digit). There is no default password.
5. **Opening setup**: the branch name, the stock location (warehouse), the **cash in the shop today**, the
   financial year (July–June by default) and the start of invoice numbers (e.g. `INV-`). Tick **Add a bank account**
   to record the shop's bank account and its balance today. Opening balances are kept permanently; later
   corrections are made with adjusting entries.
6. **Devices** (all optional): choose the receipt printer, whether a cash drawer is connected to it, the label
   printer and whether a barcode scanner is used. **Print test page** and **Open drawer** try them out. Install a
   printer's Windows driver first. Or choose **Skip hardware setup** and do it later in Settings.
7. **Backup**: the folder for backups (a USB drive or another disk is best; a warning appears if it is on the same
   drive as the data), whether to back up **automatically every day**, at what time, and how many backups to keep.
8. **Check and finish**: check the summary (**Change** goes back to a step) and press **Finish setup**.
   Everything is saved in one go. Then the **owner recovery key** appears (25 letters and digits). **Write it on
   paper and keep it somewhere safe, away from the computer.** It is the only way to set a new owner password if
   the password is forgotten. It is shown only once. Tick **I have written down the recovery key** and press
   **Open sign-in**.

If you close the window before finishing, the program asks first; nothing is saved and setup starts again next time.

## 2. Signing in

- Type your username and password and press **Enter** (or **Sign in**). Usernames are not case-sensitive.
- The eye button shows or hides the password. A warning appears if **Caps Lock** is on.
- **Remember my username on this computer** fills in your username next time. The password is never stored.
- After **5 wrong attempts** (password, PIN or recovery key) the account is locked for **15 minutes**. A manager
  can unlock it at once: after a locked-out attempt press **Ask a manager to unlock**; the manager enters their own
  username and password (the approval is recorded with both names). An administrator can also unlock it on the
  Users page.
- After **10 wrong attempts on one computer** (any usernames) sign-in pauses there for 10 minutes.
- If your session ends while you work (it expired, an administrator ended it, or your access was changed), you
  return to the sign-in screen with the reason. Sign in again.
- If an Administrator gave you a temporary password, you are asked to choose your own password straight away.
- **Sign in with a PIN** appears only when an Administrator has turned PIN sign-in on (see 7). Staff who have set a
  PIN enter their username and the 6-digit PIN. Administrators always use their password.

### Forgotten password

- **Staff**: ask the shop's Administrator to set a temporary password (Users and Permissions → Reset password).
- **Owner (Administrator)**: on the sign-in screen press **Forgot password?**, enter the administrator username,
  the **recovery key** written down at setup (dashes and spaces do not matter), and a new password twice, then
  **Set new password**. A **new recovery key** is shown: the old one no longer works. Write the new one down,
  tick the box and press **Continue to sign in**.
- There is no master password, and the developer cannot unlock the account. If the recovery key is also lost,
  the account cannot be recovered; the shop's data stays safe in its backups. Contact support for advice.

## 3. The main window

| Area | What it shows |
|---|---|
| Left menu | The logo, business and branch name, the **Simple / Advanced** switch and the modules |
| Top bar | The page name, the theme button (moon/sun), Help (?) and your name. Click your name for **Change password**, **Help and Support**, **Switch theme** and **Sign out** |
| Status bar (bottom) | Who is signed in, the branch, whether the database is connected (green dot), date and time (Pakistan time), the last backup and the version |

**Menus.** The **Simple** menu shows the daily shop tasks: Dashboard, New Sale, Products, Stock, Purchases,
Returns and Exchanges, Expenses, Reports. The **Advanced** menu shows every module. Administrators and Managers can
switch between them (the switch at the top of the menu, or Ctrl+Shift+M); Cashiers always use the simple menu.
The choice is remembered for your account. Both menus show only what your role may open.

Every module in the menus can be opened by people whose role allows it. Choices marked **Soon** (such as the network
installation modes) arrive in later updates and cannot be chosen yet.

**Theme.** The program starts in the light theme. The moon button (or Ctrl+Shift+T) switches to the dark theme,
which some people find easier in a dim shop. The choice is remembered for your account.

**Unsaved changes.** If you move to another page while typing, what you typed is kept until you come back.
If you sign out or close the program with unsaved changes, it asks first. Passwords are never kept.

**Dashboard, for the owner and managers.** You see only what your role allows.

- **Quick actions** open a page ready for the task: *Add Product* shows an empty form, *Daily Report* today's cash, and *Backup Now*
  makes the backup at once.
- **Today, this month, stock and money**: hold the mouse over a figure to read what it means (section 5j).
- **Today's sales by time**: a column for every hour, and the newest bills with their times. It is brought up to date by itself every
  minute while the page is open; the time is shown on the right. Hold the mouse over a column for the hour's sales and number of bills.
- **Needs attention** lists what is finished or nearly finished, not selling, due to suppliers, overdue from customers, missing from the
  drawer, or not backed up. The button takes you there.
- **Choose the days** for the charts and lists below: today, last month, other dates. *Daily / Weekly / Monthly* changes the columns.
  Hold the mouse over a chart for the exact amounts, or click **Show as table**.
- **Articles** shows for each article what sold, what is left, the top size, popular sizes that are finished, and what to order now.
- With several branches, choose one at the top, or all.
- The last line shows your previous sign-in. If you do not recognise it, change your password and tell the administrator.

**Dashboard, for cashiers**: a large **New Sale** button, your shift, held bills, what you sold today, and **Is it in stock?** – type an
article number to see its sizes.

## 4. Keyboard shortcuts

| Keys | Action |
|---|---|
| Ctrl+1 … Ctrl+9 | Open the 1st … 9th item of the menu |
| Ctrl+F | Go to the search box of the page |
| F3 | Find an article (opens Products with the search box ready) |
| F5 | Refresh the page |
| F1 | Help and Support |
| Ctrl+Shift+M | Switch between the simple and the advanced menu |
| Ctrl+Shift+T | Switch between the light and the dark theme |
| Ctrl+Shift+P | Change your password |
| Ctrl+L | Lock the screen (your open work stays; unlock with your password or PIN) |
| Ctrl+Shift+L | Sign out |
| Enter | The main button of a form or dialog |
| F2 … F10 | On **New Sale** only — see section 5f |
| Esc | Close a dialog or drop-down list without changes; clear a search |
| Tab / Shift+Tab | Next / previous field (the focused field has a coloured border) |

Drop-down lists can be searched: type part of a name and pick it with the arrow keys and **Enter**.

## 5. Users and Permissions

| Role | Can do (by default) |
|---|---|
| Owner | Everything, including profit, balances, salaries and closing periods. Cannot be changed |
| Administrator | Runs the system: users, roles, settings, backups, all daily work; not the owner's figures |
| Manager | Shop floor: sales with discounts and refunds, stock, receiving goods, approvals, unlocking accounts |
| Cashier | New sale, hold and resume bills, authorised exchanges, their own cash shift, available stock. Never costs, profit or balances |
| Inventory Manager | Products, prices, stock adjustments, transfers and counts |
| Purchase Officer | Purchases, receiving goods, supplier returns and payments |
| Accountant | Expenses, journal entries, financial reports |
| Auditor | Looks at figures, reports and the audit log; changes nothing |

A person can have **several roles**: they may do everything any of their roles allows.

**Staff tab**

- **Search** by name, username, role, branch or status (Ctrl+F; Esc clears). **Add user** opens the form.
- **Add a user**: full name, username, tick one or more roles, the counter (or any counter), optionally an
  existing employee record, and a temporary password twice → **Create user**. The person chooses their own password
  at first sign-in.
- Select a person to see their account in tabs:
  - **Account**: when created and last signed in; change name or username; **Unlock account**, **Remove quick
    PIN**, **Ask for a new password**, **Reset password** (temporary password); **Disable** / **Enable account**.
  - **Access**: tick their roles → **Save roles**; tick branches and choose a counter → **Save branch and counter**.
  - **Employee**: link an existing employee record or create one (employee number, job title, phone, joining date).
    Salaries are not shown here.
  - **Sign-ins**: every attempt with the result and computer. **Activity**: what they did (needs "View audit
    logs"). **Sessions**: where they are signed in now; **End** one or **Sign out everywhere**.
- Changes to roles, branches, passwords or status sign the person out at once so the new access applies.
- Accounts are never deleted: a disabled account keeps its sales and history.
- You cannot change your own account here, you can only give roles you have yourself, and only an owner can manage
  an owner. The last active owner cannot be disabled. Greyed-out entries show the reason when you point at them.

**Roles and permissions tab**

- Pick a role on the left. Its permissions are grouped (Dashboard, Sales, Inventory, Purchasing, Accounts,
  Administration). Tick or clear single permissions, or a group's own box (a dash means "some"). **Search** finds
  permissions by word (e.g. "refund"); **Show only allowed** hides the rest.
- **Save permissions** shows what changes and how many people are affected; they are signed out so the change
  applies at once. **Discard changes** goes back.
- **New role**: name, purpose, optionally start from another role → **Create role**, then tick its permissions.
  Custom roles can be renamed and deleted (when nobody has them). Built-in roles keep their names; the Owner role
  cannot be changed.
- Permissions you do not have yourself are greyed out: nobody can give more than they have.

## 5a. Products (articles)

Every article is found by its **article number**, exactly as printed on the box (`1056`, `LAD-001`, `00125`).
Leading zeros count: `00125` and `125` are different articles. Upper and lower case do not matter.

**Finding an article.** Press **F3** from any page (or open **Products**) and type the article number. The exact
article is listed first, then article numbers that start with or contain what you typed, then names. Press
**Enter** (or scan a barcode) to open the exact article straight away. Use the category and status lists to narrow
the list; it shows 50 articles a page.

**Adding an article.** Choose **Add article** and fill in the article number, name, category, purchase cost and
retail price. **More details** holds the brand, supplier, supplier's article number, material, gender, season,
collection, wholesale price, lowest selling price, reorder level, **counted in** (pairs for footwear, pieces for
accessories such as bags, socks and polish), **maximum stock per size** (more is shown as overstock) and notes; a name you type that does not exist yet
(a new brand, for example) is added for you. Under **Sizes and colours** choose the size system and type the
colours (`Black, Beige`) and sizes (`36-41`, `36, 37, 37.5`, or labels such as `S, M, L`); tick *half sizes* to add
36.5, 37.5… to a range. Every colour is created in every size, and each gets its own code (SKU) such as
`1056-BLK-36`; you never need to type it. Photos can be added too.

**An article's page** (open it from the list) shows:

- **Stock by size and colour**: a table with colours down the side and sizes across the top. Green is in stock,
  amber is low (at or below the reorder level), red is out of stock, and grey means that size is not made in that
  colour. **Enter opening stock** turns the boxes into fields: type the pairs you counted and press **Add**. The
  pairs are *added* to the stock as a numbered stock adjustment (`ADJ-000001`); stock is never typed over. If your
  role cannot approve adjustments, a manager enters their username and password to approve it.
- **Sizes, colours and barcodes**: every size and colour with its code, price and stock. Add more sizes or colours,
  select one to give it its own price or reorder level or to switch it off, scan the manufacturer's barcode into it,
  or let **Create missing barcodes** give each one an internal Code 128 barcode.
- **Photos** (up to 8; the one marked *Shown in lists* appears in the product list), **Price history** and
  **Stock movements**.

**Change** edits the article; a new retail price or cost applies to every size that still had the old one.
**Copy as new article** makes a new article with the same details, sizes, colours and photos (no stock).
**Deactivate** hides an article from sale and from the normal list without losing its history.

**Changing many prices at once.** Tick articles in the list, choose *Retail price* (or *Purchase cost*), how to
change it (set to, increase/decrease by rupees or by %) and press **Apply**. Nothing changes if any price would go
below an article's lowest selling price.

**Excel.** **Template** saves an empty workbook with the columns, a list of categories and instructions: one row per
size and colour, article number and the other text columns as text so leading zeros stay. **Import from Excel**
shows a preview first: each row is *Ready*, *Already exists* (never changed by an import) or *Needs fixing* with the
reason. Only complete articles are imported. **Export** saves the articles that match the current search.

Purchase costs are shown only to people allowed to see them.

## 5c. Stock (inventory)

Stock is never typed over. Every change is a numbered document, and the stock ledger keeps it permanently: what changed, where, at
what cost, who did it, who approved it and why. A mistake is corrected with another adjustment, never by editing.

**Stock.** Type an article number and press **Enter** to open it: its photo, retail price, and a size × colour grid.
Choose what the grid shows: **Available** (can be sold), **Reserved** (set aside for a transfer), **Damaged** or
**Total**. Below the grid is the stock in each location; **Show stock history** lists every movement. People allowed
to see purchase costs also see the average cost and the value. The **Alerts** tab lists low and out-of-stock sizes,
slow-moving and dead stock (choose the number of days), overstock, colours with missing sizes and how many to
reorder. The **Locations** tab shows your shops and store rooms; an inventory manager adds a location (for example
*Store room*), renames it, makes it the main location (sales take stock from there), or switches off an empty one.

**Stock Adjustments.** Choose the location and the reason: *Damaged* (moves good pieces to damaged), *Damaged written
off*, *Damaged repaired* (damaged back to good), *Missing*, *Found*, *Given as sample*, or *Correction*/*Other*
(type a minus sign to take pieces out, e.g. `-2`). Find the article, type the pieces under the sizes, press **Put on
the list**, and repeat for more articles. **Post adjustment** changes the stock at once if your role may approve
adjustments; otherwise **Send for approval**, and a manager approves or rejects it (with a reason) on the
*Adjustments* tab.

**Stock Transfers.** Choose *From* and *To* (another location or another branch), put the sizes on the list and
**Save transfer**. Then, on the *Transfers* tab:

1. **Approve**: the transfer gets its number (`TRF-000001`) and the pieces are reserved so they are not sold.
2. **Dispatch** when the stock leaves: it is now *on the way* and counted at neither location.
3. **Receive** where it arrives: type the pieces that actually arrived. If everything arrived the transfer is
   completed; if some are missing, a manager presses **Complete**, which writes the missing pieces off.

A transfer can be cancelled before it is dispatched.

**Stock Counts.** Choose the location and what to count (everything, one category, one brand or one article) and
press **Generate count sheet**. Type the pieces counted next to each size, or scan barcodes into the scan box (each
scan adds one; an item not on the sheet is added). **Save counts** as you go, **Count the rest as 0** for anything
not found, then **Send for approval**. A manager checks the differences (*Only differences*), sends it back for a
recount, or presses **Approve and post differences**: the stock is corrected to what was counted (`CNT-000001`).

**Reports.** The stock reports (article-wise, size-wise, colour-wise, location stock, size and colour matrix, movement history,
valuation, ageing, dead, slow and fast-moving, low and out of stock, damaged, count differences, reorder and reconciliation) are on
the **Reports** page under *Inventory* (section 5n). The stock reconciliation checks that the stock ledger, the stock balances and
the accounts agree; it lists anything that does not.

## 5d. Purchases

Most purchases are entered in one go on **Purchases → New purchase** (a direct purchase): the goods go into stock and
the supplier's bill goes on their account at the same moment.

1. Choose the **supplier**, the **location** the goods go into, the **date** and the **supplier's bill number**. The
   due date is filled in from the supplier's payment terms unless you type one.
2. Type the **article number** and press Enter. Type the **price each** (what the supplier charges per pair) and,
   if the shop price changes, the **new retail price**. Then type the pairs under each size of the colour, for
   example *1056 Black: 36 = 5, 37 = 10, 38 = 15, 39 = 10, 40 = 5* (45 pairs), and press **Put on the list**.
   Repeat for other colours and articles. An article that is not in the system yet is added with **New article**
   without leaving the purchase; it opens on the purchase as soon as it is saved.
3. Type any **discount**, **freight** and **tax**. The **total amount** is worked out. Discount, freight and tax are
   spread over the pairs by value, so the stock carries what it really cost (the *landed cost*).
4. Type the **amount paid now** (all of it for a cash purchase, part or nothing for a credit purchase), how it was
   paid and the reference (slip, cheque or transaction number). The **outstanding** balance stays on the
   supplier's account.
5. Press **Enter purchase** and confirm. The purchase gets numbers (`PI-` for the bill, `GRN-` for the goods) and
   the purchase invoice can be printed.

If the same supplier bill number was already entered, the program refuses it ("INV-0042" and "inv 0042" count as the
same), so a bill is never entered twice. A posted purchase cannot be changed: send wrong goods back with a return.

**Purchases** lists every purchase; choose *Not fully paid* or *Overdue* to see what is still owed. Select one to see
its lines, the landed cost of each size, its payments, **Print invoice**, or **Return goods from this purchase**.

**Purchase orders** (optional, for goods that come later or in parts): **New order**, put the sizes and prices on the
list, then **Save and approve** (or save a draft for a manager to approve). When goods arrive, select the order,
type the pairs that came in **Arrived now** (all or part), the location, any discount/freight/tax and the delivery
note, and press **Receive into stock**. Receive the rest when it comes; if nothing more is coming, **Close order**
with a reason. When the supplier's bill comes, enter it on **Supplier bills**: choose the supplier, tick the goods
receipts it covers, type the bill number and press **Enter bill**. The stock is already in, so the bill only adds to
what is owed (never to the stock).

**Returns to supplier**: choose the supplier, the location the goods leave from, the purchase (if known), the reason,
put the sizes going back on the list and press **Return goods**. The supplier credits the price last paid to them,
which reduces what is owed.

## 5e. Suppliers

**Add supplier** and fill in the name, company, contact person, phone, WhatsApp, email, address, NTN, STRN, payment
terms (days of credit; 0 = pays on delivery), credit limit and notes. Select a supplier to see their **balance**
(what is owed, or an advance paid to them), bills, payments, what is **overdue**, the bills still to pay with their due
dates and the full account with a running balance.

- **Record payment**: amount, date, how it was paid, reference, and whether it is for one bill or on account (oldest
  bills are settled first). Paying more than is owed keeps the rest as an advance for the next bill. The payment
  voucher (with the amount in words and the balance before and after) opens in the print preview at once or later from
  the **Payments** tab; it prints on A4 or A5.
- **Take back a payment** entered by mistake: choose it on the **Payments** tab, write why, and take it back. The amount is
  owed again and both entries stay in the account.
- **Opening balance**: what was owed to the supplier (or paid in advance) on the day the shop started using the
  program. It is entered once.
- **Print statement**: the supplier's account on A4.
- The **Ageing** tab shows what is owed to each supplier by how late it is: not due yet, 1–30, 31–60, 61–90 and
  over 90 days after the due date.

Only people allowed to see supplier costs see prices, totals and balances.

## 5f. New Sale (point of sale)

Open **New Sale** (simple menu) or **Point of Sale** (advanced menu). The cursor is already in the article box.

1. **Type or scan the article number** (or a barcode) and press **Enter**. The article appears with its photo, price
   and the sizes and colours in stock. Part of a name or number shows a short list: pick with the arrow keys and
   **Enter**.
2. **Choose the colour and the size.** Each shows how many are left; sold-out ones are greyed out. A single colour or
   size is chosen for you; a scanned barcode chooses both.
3. **Type the quantity** (1 by default) and press **Enter** or **Add to bill**. The cursor goes back to the article
   box for the next item. Use **−** / **+** on the bill to change a quantity, **×** to remove an item.
   When staff are registered, **Sold by** names the salesperson the bill counts for. Someone whose user account is linked to
   their employee record is chosen by themselves.
4. **Take the payment.** Click how the customer pays (Cash is chosen). For cash, type the **cash received** (empty =
   exact amount): the **change** is shown at once. For a card, type only the **slip or approval number** from the
   card machine — never the card number. Easypaisa, JazzCash, Raast and bank transfers need the transaction number.
   Card and wallet payments are only recorded here; take them on the machine or phone as usual.
5. Press **F10** (or **Complete sale**). The invoice number and the change to give are shown; the bill is cleared.
6. **Print the receipt** with **Print receipt (F9)** — or it prints by itself when Settings → Till says so. If the
   printer has a problem, the sale is still saved: fix the printer and press **F9**. A receipt printed later says
   "REPRINT".

| Key | On New Sale |
|---|---|
| F2 | Go to the article box |
| F3 | Choose or register the customer (walk-in customer by default) |
| F4 | Today's offers, a coupon code, and your own discount on the selected item or the whole bill — type an amount (500) or a percentage (10%) |
| F5 | Hold the bill (give it a name, e.g. "Lady in red"); its pieces are kept aside |
| F6 | Held bills: resume one (Enter) or throw it away |
| F7 | Price check: prices and stock of every size and colour, without selling |
| F8 | Go to the payment (or open the split payment) |
| F9 | Print the last receipt again |
| F10 | Complete the sale |
| Esc | Close the open panel |

- **Split payment / credit**: **Split / credit** lets the customer pay in parts (e.g. part card, part cash). **Rest
  on the customer's account** puts the unpaid part on a chosen customer's credit (partial payment); this works only
  for a registered customer with a credit limit that is not used up.
- **Members and VIP customers**: choose the customer (**F3**) and their discount is taken off by itself. **Use … points**
  pays with the points they have; take the rest in cash or another way.
- **New customer** (F3): a name is enough. **Join the membership** lets them collect points. Tick **agrees to receive
  messages** only when the customer said so.
- **Share the receipt** (after a sale, or from Sales History): see section 5k.
- **Wholesale**: tick **Wholesale** to use the wholesale prices for the bill.
- **Discounts**: up to the shop's limit (Settings → Till, 10% by default) for staff who may give discounts. Larger
  discounts, or any discount by a cashier without that permission, need a manager: when you complete the sale a panel
  asks for the manager's username and password.
- **Offers** of the shop are taken off by themselves. The bill shows the offer under each item and its total above the
  amount to pay. **F4** lists today's offers; **Take off** leaves one out of this bill, for example when the customer does
  not want it. Type a **coupon code** there too; the till says what the bill still needs for it.
- An item that would go below its **lowest price** needs a manager, also when an offer causes it.
- **Cancel bill** removes everything from the screen (nothing is sold). A cashier needs a manager for this too.
- **Sales history** shows your sales of today (managers see every sale and can search by invoice or customer, and
  pick dates). **Print receipt again** opens the print preview (see "Receipts and invoices" below).
- Nothing extra is needed to sell: no scanner, cash drawer, printer, touchscreen or internet.
- **Return or exchange** (on the till) opens the returns desk — see section 5g.

## 5g. Returns and Exchanges

Open **Returns and Exchanges** in the menu (or **Return or exchange** on the till). Cashiers can exchange; refunds
need a manager or the owner.

1. **Find the sale.** Scan the barcode at the bottom of the customer's receipt, or type the invoice number (`INV-000012`
   or just `12`), an article number, the customer's phone or name, and/or pick the dates → **Find sale** (Enter). One
   sale opens straight away; when several are found, double-click one (or **Open this sale**). The original invoice is
   never changed.
2. **Choose the pieces brought back** with **+** / **−** (or **All**). For each item choose the **condition** — *Good –
   back on the shelf*, *Damaged or worn*, *Faulty (manufacturing)* — and the **reason**. Good pieces go back on sale;
   damaged and faulty ones go to damaged stock, never back on sale. The value shown is what the customer paid for
   those pieces (discounts included).
3. **Refund** — choose how the value goes back: cash, card reversal, bank transfer, Easypaisa, JazzCash, Raast (with
   the transaction number), or **Customer credit** (put on the customer's account, to spend at the till later; for a
   walk-in sale find the customer by phone or name). Money back is never more than was paid in money for the sale.
   **— or — Exchange**: type or scan the new article, choose the size and colour (pieces left are shown; double-click
   or **Add**), and add as many items as needed. The screen shows the difference:
   - *Equal value*: nothing to pay (e.g. 1056 Black size 38 → 1056 Black size 39). Another size or colour of the same
     article keeps the price the customer paid, even when the offer is over. Other articles get today's offers.
   - *Customer pays*: choose how, and type the cash received to see the change.
   - *Pay back*: choose how the difference goes back.
4. **Complete return** / **Complete exchange**. If the sale is older than the shop's period, or the refund is above
   the approval amount, a panel asks for a manager's username and password. Then the receipt is printed (or **Print
   the receipt**, as set in Settings → Till), and **Next return** starts again. Pressing Complete twice never records
   it twice.

When the customer used or earned loyalty points with the sale, the screen says how many go back and how many are taken
back. Points that paid for the items go back as points, never as cash.

The **Refund history** tab lists returns and exchanges with what was paid back, credited or exchanged, the return
rate, and totals by reason, condition, way of paying back and article; select one and **Print receipt again** (it opens
the print preview). Staff
who may not see all sales see their own returns of today.

**Receipts and invoices.** Every sale, return, exchange and customer payment receipt shows the shop's logo, the shop's
name and address, the article number of each item in large letters with its description, size and colour, the totals,
how it was paid, the change and, for a sale on the customer's account, what the customer still owes. It ends with
"Thank you for shopping!" and the developer's line *Software Support WhatsApp: 0371 2218055* — this number is the
software developer's, for help with the program; it is not the shop's number for orders or customers.

- The paper is chosen in Settings → Receipts and invoices: **58 mm** or **80 mm** receipt roll, **A4** or **A5** invoice.
  A long invoice continues on more pages with the table heading and "Page 2 of 3".
- **Print preview** opens before anything is printed on paper: receipts printed again, payment receipts, vouchers,
  statements, purchase invoices, shift reports, reports and labels. Choose the **printer** (the one Windows normally uses
  is already chosen) and the number of **copies**, for receipts also the **paper**, then **Print** or **Save as PDF**.
  **Enter** prints and **Esc** closes.
- A new receipt at the till prints at once when a receipt printer is chosen in Settings. Without one, the preview opens.
- **Another printer (Windows print window)** opens the window of Windows. That window may say that a preview is not
  available; the pages were already shown in the program's own preview.
- In a PDF of a receipt the logo is in colour and the support line opens WhatsApp when clicked.
- A receipt printed again later shows the shop's details as they were on the day of the sale, also after the name,
  phone or footer were changed in Settings. It is marked "REPRINT" and written in the activity log.
- No printer is needed to sell. If the printer is off or out of paper, the sale is saved and the receipt can be printed
  later.

## 5h. Cash and Shifts

Open **Cash and Shifts** in the menu.

On a new, replaced or renamed computer the page first offers **Use this computer as Counter 1** (the owner or an
administrator presses it, once, on the computer with the cash drawer).

1. **Open the shift**: count the cash in the drawer (type how many of each note, plus coins) → **Open shift**. If the amount
   is not what the last person left, write why.
2. **During the day** sales and refunds are added by themselves. Enter other cash here: an expense paid from the drawer,
   other cash received, cash added or taken out by the owner, petty cash, a bank deposit. Some need a manager's username
   and password.
3. **Close the shift**: **Count the cash and close**, and count again. The program shows what should be there and the difference. A difference needs a note
   and, above the shop's limit, a manager. The closing report can be printed.
4. **Hand over** passes the drawer to the next cashier, who confirms with their own password.

A wrong cash entry is corrected with **Correct the selected entry**, which adds the opposite entry; nothing is ever deleted. **Cash
reports** (Manager, Accountant, owner) show daily cash, ways of paying, cashiers and differences.

## 5i. Expenses

**Quick way:** on the dashboard press **Add Expense**.

**Enter an expense.** Click the category, type the amount, choose how it was paid → **Save expense**. That is enough.
You can also add what it was for, who was paid, a bill number, a photo or PDF of the bill, and notes. The date is today
unless you change it.

- **Not paid yet**: choose *Not paid yet* and, if known, the date to pay by. The bill is listed under *Bills to pay*
  until you open it and press **Record the payment**.
- **Paid with cash**: choose where the cash came from — the till's drawer (a shift must be open), petty cash, or the
  owner's own money.
- **Waiting for approval**: expenses above the shop's limit wait until someone who may approve them agrees, or that
  person types their username and password straight away. The shop starts with the limit 0, so **every** expense is
  approved; change it in Settings → Expenses.
- **The same again?** When an expense with the same category, amount and date is already there, the program asks first.

**A mistake?** Recorded expenses are never changed or deleted. Open it → **Reverse this expense**, write why, and enter it
again correctly. Both stay in the list. **Print voucher** prints an A4 expense voucher for signatures.

**Not here:** shoes bought for the shop (Purchases), freight on a purchase (enter it on the purchase), payments to
suppliers (Suppliers) and money the owner takes home (**Owner's money**).

- **Reports**: daily, monthly and yearly expenses, by category, by way of paying, budget and actual, bills to pay, trend,
  and *Where the money went* (shop costs, stock, freight, suppliers and owner, apart). **Save to Excel** saves the table.
- **Monthly budget**: type what each category may cost in a month; the bars show how much is used.
- **Owner's money**: money the owner took out or put in. It never counts as an expense or income.
- **Categories and regular expenses**: add or rename categories, switch off unused ones, mark one as private, and set up
  regular expenses such as rent. A regular expense **only reminds you**: when it is due press **Enter**, check the
  amount and save; or **Skip**. It can never be entered twice for the same date.

## 5j. Accounts

**For the owner.** The dashboard answers three questions: what the shop earned **today**, what it earned **this month**,
and what it has and owes **right now**. The link below the figures leads to the accounts. People without permission see only the sales, or
nothing.

- **Gross profit** is what is left of the sales after the cost of the shoes sold.
- **Operating profit** is what is left after rent, salaries and the other costs of the shop as well.
- **Net profit** is what is left after everything, including income tax if your accountant entered it.
- Cash or bank **below zero** means something was not entered, usually the opening balance. Enter it under
  Vouchers → Opening balances.

**Reports.** Choose a report and a period → **Show**. *Profit and loss* starts with a sentence in plain words. *Daily
profit* can look bad on the day the rent is entered; judge the month. The reports by article, size, colour, category and
brand show **gross** profit: they do not include rent or salaries. **Save to Excel** saves the table.

**Customers.** Choose a customer → **Payment received**, type the amount → **Receive payment**. It is not a second sale.
The program offers to print the payment receipt (what was owed, the amount received and what is still owed); later,
choose the payment in the statement → **Print payment receipt**.
*Balance from before* enters, once, what the customer owed before the program was used. *Write off* is for money that will
never come.

**Gift cards.** **Sell a card**, **Add money**, or **End a card** (pay the rest back, or keep it when the card expired).

### For the accountant

- **Books**: trial balance, general ledger, journal, cash book, bank book and the check of the books.
- **Vouchers**: *Money paid*, *Money received*, *Transfer* (between cash and banks), *Journal* and *Opening balances*. Sales,
  purchases and expenses post by themselves and are never entered here. A wrong voucher is opened, given a reason and
  **taken back**; both stay in the books.
- **Banks**: add a bank account, choose which account each way of paying goes to, and compare the books with the bank's
  statement. Tick what is on the statement; **It agrees: finish** works only when the amounts are equal.
- **Chart of accounts**: balances, the entries behind each, renaming, and new accounts.
- **Closing**: check the books, then close a month that has ended. After that, nothing can be entered or changed in it.
  Closing the **year** is final: it moves the profit to retained earnings. Make a backup first. Only the owner can close,
  unless they give the permission to someone else.

Ask support for the list of accounting assumptions and show it to your accountant before the first month is closed.

## 5k. Customers

Open **Customers** in the advanced menu. People who just walk in need no entry; add those who buy on credit, collect points
or want their receipts sent.

- **Customers.** Search by phone, name or ID, or choose a group (members, VIP, who owe money …). **New** adds one. A chosen
  customer shows the balance, points, level, purchases, returns, favourite articles and the **statement**, which can be
  printed or saved as a PDF. **Switch off** hides a customer from the till; nothing is deleted.
- **Receive payment** opens the **Payments** tab with the customer chosen.
- **Payment reminder** opens WhatsApp with a polite message. It works only when the customer owes money and agreed to
  messages. **You** press Send in WhatsApp; the program cannot see whether it was sent or arrived.
- **Loyalty** (owner). Switch points on, and type how many rupees give one point, what a point is worth, the fewest points
  to use at once, after how many months they expire, and the VIP discount. An example shows what it means. Add
  **levels** such as Silver and Gold, with the points needed, a discount and extra points. A customer gets the better of
  the level's and the VIP discount, never both.
- **Points** of a customer: every change with its receipt. The owner can correct them with a reason.
- **Gift cards**: sell, add money, end a card. Choose a card to see its whole history. A card can be used in parts and never
  for more than is on it.
- **Reports**: customer ledger, outstanding balances, purchases by customer, loyalty summary and loyalty history.
  **Save to Excel** saves the table.

**Sharing a receipt.** Press **Share the receipt** after a sale, or **Share** in Sales History.

1. **Save as PDF** keeps the receipt as a file.
2. Tick **The customer wants the receipt sent to them**. Without it nothing can be sent.
3. **Open WhatsApp** opens the chat with the message typed. Attach the PDF there if it is wanted, and press Send.
4. **Send e-mail** sends the PDF by e-mail when a mail account is set up (Settings → E-mail for receipts).

## 5l. Promotions

Open **Promotions** in the advanced menu. A manager or the owner sets up the offers; the till does the rest.

**A new offer**

1. **New offer.** Type the **name** (it is printed on the receipt) and choose the **kind**: percentage, rupees off, articles,
   a category, a brand, size or colour clearance, buy one get one, buy two, a bundle, a bill amount, members, a coupon code,
   or wholesale. A line below explains the kind, and another shows what the customer gets.
2. Type the discount and choose the **first and last day**.
3. **What is on offer**: choose articles, categories, brands, collections, colours or sizes. Choose nothing for every article.
   With two kinds (Sandals and Black) an item must fit both.
4. **Conditions**, if any: the fewest pieces, the least amount, only members or one kind of customer, and on how many bills.
5. **Save offer.** It starts by itself on its first day and ends after its last day.

**When two offers fit the same item** the lower **priority** number wins; with the same number, the one that saves the
customer more. They are added up only when both are ticked **Can be added on top of other offers**. A cashier's own discount
comes after the offers, and the members' discount last. Members do not get their own discount on pieces in an offer unless it is
ticked.

**Lowest price.** Choosing an offer lists the articles it would sell below their lowest price. The till then asks for a
manager each time, unless someone who may approve large discounts ticked **May sell below the lowest price**.

**After an offer was used** you can change its name, last day, limits and priority, or switch it off. To change what it
gives, press **Copy** and switch the old one off. Every change is listed under **History**.

**Coupon codes.** Save an offer of the kind *Coupon code*, then add a code (EID20), or let the program make many that each
work once. **Reports → Coupon codes → Save to Excel** gives the list for printing.

**Collections.** Eid, Summer, Winter, Bridal, New Arrivals, Clearance Sale and Back to School are there. Add your own names, and
put articles in by their numbers (1056, 1057). One article can be in several.

**Reports.** *How well offers worked* shows the bills, pieces, discount, sales, returns and (for people who may see it) the
profit of each offer, beside the average bill without an offer. There are also the bills, articles, codes and collections.

## 5m. Employees

Open **Employees** in the advanced menu. Managers look after staff, attendance and targets. Salaries, commission rules and pay show only
to people with "View salaries" (the owner and the accountant).

**Employees.** Press **New employee** and type the name, designation, phone, joining date and branch, and if you may see them the
salary and commission rule. Link the **user account** of someone who signs in: their own bills then count for them. When someone
leaves, press **Has left** and choose the last day; nothing is deleted, and **Works here again** brings them back. Switch off their user
account on the Users page as well.

**Attendance.** Choose the day, press **Everyone else is present**, change those who were not, and **Save attendance**. Times can be typed like
10, 9:30 or 930 pm. Record leave on the right, also ahead. Days marked absent, half days and unpaid leave lower the suggested salary; days
nobody marked do not.

**Sales targets.** Choose a person and type the target. It counts from that month on until you set another. Months that are over
cannot be changed.

**Commission rules.** A rule gives a **percent of sales** or **rupees for each pair**, other rates for some categories, and a **bonus** for
reaching the monthly target. Give the rule to people in their employee details. A changed rule counts for later sales only. When a
pair comes back, its commission is taken back by itself.

**Salaries and commission.** Choose the month and the person.

1. Under **Payment** choose how it is paid, or **Pay later**.
2. **Record salary**: the program suggests the salary less unpaid days; add or take off what is needed.
3. **Approve** the commission. *Where it comes from* lists the sales and returns behind it. Commission paid and then lost
   through a return is taken off the next one.
4. **Pay** what was recorded for later. **Take back** undoes a wrong entry with a reversing entry, and the month can be done again.

Each entry is an expense in the accounts, once. Do not enter the same salary on the Expenses page again.

**Reports.** Sales by employee, attendance, targets, performance, commission to pay, commission paid, and salary expense; each can be
saved to Excel.

## 5n. Reports

Open **Reports**. On the left is the **report library**: the reports you may open, in seven groups: Sales, Inventory, Purchases, Customers, Expenses,
Financial and Administration. Type in **Find a report** to find one by name, or choose one category to
shorten the list. The report that is open stays on the screen while you look.

1. Choose a report. Its name and what it shows are at the top.
2. Choose the **dates** (Today, This week, This month, … or **Choose dates**) and, where the report has them, the branch, location,
   article number, category, customer or account. Reports of how things are now (stock) and statements at a day need only that day.
3. Press **Show report** (or Enter).

On the report:

- The **main figures** stand in boxes at the top: they are totals of the rows shown (in a statement, its bold lines).
- The **totals** stay in view at the bottom of the table while you scroll.
- **Chart** shows the report as a chart: columns over time for daily, weekly and monthly reports, or the largest twelve of a list.
  Press it again for the table. Lists of single bills, payments and entries have no chart.
- **Search in the report** keeps the rows that contain every word you type; the totals then add up only those rows.
- **Sort** with the list or by clicking a column heading (again for the other way round). **Group** puts the rows under a heading
  for each value of a column, with the sums of each group.
- Long reports come in pages of 100 rows: **Previous** and **Next**. The totals are always of the whole report.
- **Excel**, **CSV** and **PDF** save the report exactly as it is on the screen (searched, sorted, grouped), with the shop's name and
  address, the period, the filters, who made it and when, and the developer's footer. You need "Export data" for these.
- A supplier payment that was taken back is listed again, below zero, on the day it was taken back.
- **Preview and print** shows the A4 pages; there you choose the printer and press **Print**. Every page has the logo heading or a short heading, the column headings,
  and at the bottom the footer and "Page 1 of 3". Wide reports are printed turned sideways.

Each saved file and each print is written in the activity log. A report you may not see is not in the list, and the program
refuses it also if asked another way.

## 5o. Barcode and Labels

Shoe box labels are **optional**: the shop sells, counts and receives stock without any barcode, scanner or label printer.
A label shows the shop's logo and name, the **article number** and **size** in large bold letters, the colour, the product name,
the price and, if you like, a barcode or QR code:

```
YOUR SHOP NAME
ARTICLE: 1056
SIZE: 38
COLOUR: BLACK
PRICE: PKR 3,500
||||||||||||||||||||||
```

You need the "Print labels" permission (Manager, Inventory Manager and Purchase Officer have it).

**Adding items.** Open **Barcode and Labels** and:

- scan or type a **barcode** or **item code (SKU)** and press Enter: that size and colour is added (scan again for another label);
- type an **article number** or name and press **Find**: its sizes and colours are listed; press **Add** for one or **Add all**;
- choose **Goods received from a supplier** and press **Add goods received**: one label for every piece received.

From **Products** you can also press **Labels for all sizes** or **Label for this size** on the "Sizes, colours and barcodes" tab.
After receiving goods in **Purchases**, the program asks whether to print one label per piece; **Not now** leaves everything as it is.

In the list, type the number of **Labels** for each line, or use **1 label each** or **1 per pair in stock**. Then press
**Preview and print**: check the pages, choose the printer and press **Print labels**.

**Which code is printed.** An item's own barcode (for example the manufacturer's EAN-13 on the box) is printed exactly as
it is. An item without a barcode gets its item code (SKU) as a Code 128 barcode, which the till also finds. The program never
makes up manufacturer numbers. Barcodes are added in **Products** ("Add barcode", or "Create missing barcodes" for the
shop's own codes); a barcode already used by another item is refused.

**Label setup** (right side): label size (50 × 25, 50 × 30, 50 × 40, 60 × 40, 70 × 50 mm or a custom size), **label printer**
(a roll of labels; the printer is the label printer of Settings › Devices) or **ordinary printer** (A4 label sheets, with the
space between labels and around the sheet), the margin inside a label, the printer's **dots per inch** (203 or 300 for most
label printers, 600 for office printers; see the printer's box), barcode, QR code or no code, and whether to show the logo
and the product name. The preview changes as you choose. **Save setup** keeps it for everyone (needs "Manage settings");
otherwise the changes are used only for this printing. If the preview warns that bars are very thin, use a wider label or
a QR code.

**Print history** lists every printing: when, by whom, for what, how many labels, the size and the printer. Choose one to
see its items; **Print again** adds them to the list with today's prices. The history cannot be changed or deleted.

## 5p. Tax and FBR (Accountant, Owner; Manager and Auditor can look)

Sales tax is charged only when Business details say **Registered for sales tax** (with NTN and STRN). The program has no
rate of its own: the accountant sets them up.

- **Tax groups**: **Add tax group** with a name (e.g. "Footwear"), the rate, and whether shelf prices **include** the tax
  or have it **added on top**; or tick **Exempt** for goods with no tax. **Add rate from a date** sets a new rate from today
  or a later day; earlier sales keep their rate. **Give a whole category this group** sets the group of every article in it;
  a single article gets its group in the product form (More details).
- **Rules**: rounding per item or once per bill, and tax after discounts or on the full price → **Save tax rules**.
- At the till, prices with tax added show "+ 18% tax" and the bill shows "Sales tax (added)" or "(included)". Returns give
  back the tax that was paid. The **Tax** report (Reports › Sales) shows tax by group and rate.
- **FBR setup** (optional): FBR POS reporting is off. It can be switched on only when every line of the checklist is
  ticked: registration confirmed, requirements verified, the official API document named, the POS ID, address and
  credential entered and **Test connection** passed, and an official FBR connection added to the program by the developer.
  Until then receipts are ordinary receipts. If the shop must report by law and reporting is off, the till shows a warning.
- **FBR queue** (when live): every sale and return waits to be reported; failures are tried again by themselves; refused
  ones show the error history and can be **sent again** after fixing. **Reconcile** compares a period's sales with what FBR
  accepted.

## 5b. Categories and Brands

The shop starts with 16 footwear categories (Ladies Shoes, Ladies Heels, … Accessories). People allowed to manage
categories add new ones, rename them, move them up or down, and switch off those no longer used (articles keep
their category). **Count as accessories** puts the cost of a category under accessories instead of footwear in the profit
reports, from the next sale on. Brands work the same way and are also added when typed on an article.

## 6. Change password, PIN and recovery key

Open **Change password** from the menu under your name (or Ctrl+Shift+P).

- **Change password**: your current password, then the new one twice.
- **Sign-in PIN** (staff, when PIN sign-in is turned on): enter your current password and a 6-digit PIN twice,
  then **Set PIN**. Easy PINs such as 111111 or 123456 are refused. **Remove my PIN** turns it off for you. When
  an Administrator resets your password, your PIN is removed too.
- **Recovery key** (Administrators): **Create new recovery key** with your current password if the written-down key
  was lost or seen by someone else. The old key stops working. Write the new key down; it is shown only once.

## 7. Settings

- **Business details** (Administrator): name, branch, address, shop telephone, WhatsApp and e-mail, tax
  registration (NTN, STRN), financial year, invoice prefix, exchange policy and receipt footer → **Save details**.
  **Discard changes** puts back the saved details. Managers can see but not change them.
- **Regional and language**: currency PKR (Rs), Pakistan, Asia/Karachi time and dates like 22-Dec-2026 are fixed. Choose
  **English** or **اردو Urdu** → **Save language**. Urdu changes the menu, page titles, till totals, the customer display and
  the headings of receipts (printed in English and Urdu), and puts the menu on the right with the window right to left. The
  pages themselves, numbers and dates stay in English, left to right.
- **Logo**: **Choose image…** (PNG or JPEG, up to 2 MB) or **Use built-in logo**. Saved at once; shown on the
  sign-in screen, the menu, the dashboard, receipts and reports. A logo without a background gets a white or black one, so that
  it can always be seen.
- **Devices on this computer** (all optional, all off at first; the till works with none of them). Tick a device to
  switch it on and see its options and tests, then **Save devices**:
  - **Receipt printer**: choose it (install its Windows driver first). *Print the receipt automatically after each sale*
    (the same choice as on the Till card). *Cash drawer connected to the receipt printer*: it opens for cash payments;
    if it does not open with **Test cash drawer**, try another *How the drawer is opened*. **Test receipt printing**
    prints a test page through Windows; **ESC/POS test** (optional) shows whether the printer understands ESC/POS.
  - **Label printer**: choose it; **Test label printing** prints one sample label with its barcode, to scan.
  - **USB barcode scanner**: scan any barcode into the test box. It says whether the code came from a scanner (fast,
    with Enter) or was typed. On the till, a scan then also works when the cursor is not in the article box.
  - **Customer display on a second screen**: connect the second monitor and set Windows to *Extend these displays*.
    The customer sees the logo, each item with its size, colour and price, the running total, then the final amount,
    what was paid, the change and "Thank you for shopping!". **Test customer display** shows a sample on that screen
    (or in a window on this screen when no second screen is found).
  If a device is missing or fails, the sale is still saved: the till says what happened (for example "the receipt did
  not print … press F9") and you carry on.
- **Till**: the largest discount staff may give without a manager (% of the bill) and when receipts are printed
  (a Print button after each sale, always, or never) → **Save till settings**.
- **Receipts and invoices**: the receipt paper (58 mm, 80 mm, A4, A5), the letter size (7–14 points), the margins of
  rolls and of A4/A5 pages, how many copies print each time (1–5), a barcode or QR code of the invoice number (or none),
  and the printer for A4 and A5 invoices → **Save receipt settings**. The shop's own closing words and exchange policy
  are typed in Business details.
- **Returns and exchanges**: the shop's refund and exchange periods in days (leave empty until the shop has decided:
  no period is assumed), the refund amount above which a manager approves (0 = every refund by staff who may not
  approve refunds), whether money may be paid back at all, and where damaged and faulty returns go → **Save return
  policy**.
- **Cash and shifts**: whether the till needs an open shift, the notes to count, and the amounts above which a manager
  approves till expenses and closing differences → **Save cash rules**.
- **Expenses**: the amount above which an expense needs approval (0 = every expense) → **Save expense rule**.
- **E-mail for receipts** (optional): the mail server, port (usually 587), address, user name and password of the shop's mail
  account → **Save mail account**. Your mail provider tells you these; some need a separate "app password". The password
  is stored encrypted and never shown again.
- **Sign-in**: **Allow staff to sign in with a 6-digit PIN**. Off by default. **Lock the screen after** (minutes
  without use, 1–120, default 5) and **End sessions after** (hours, 1–24, default 12) → **Save screen lock and
  sessions**.
- **Where the data is stored** shows the data folder; **Open data folder** opens it.

## 8. Backup and Restore (Administrator, Manager)

A backup is one file that holds the whole business: products and photos, the logo, sales, stock, accounts,
customers, staff, users and every setting. Make one **at the end of every business day** and keep copies in more than
one place. The dashboard shows the last backup and the next automatic one, and warns when a backup failed.

**Back up now**

1. Choose a folder (**Browse…**), preferably a USB drive, or keep the default backup folder.
2. Press **Back up now**. The file (for example `ApexSolePOS-backup-20261213-183000.apexbak`) is compressed, checked
   and copied to the extra places (below). A `.sha256` file next to it holds its checksum.

**Automatic backups** (Administrator)

- **How often**: every day, once a week (choose the day) or once a month (day 1–28), at the chosen time. The backup
  runs while the program is open; if the computer was off at that time, it is made shortly after the next start.
- **Keep**: how many backups to keep. Only older backups made by this program are removed, never other files.
- **Also back up each time the program is closed**: closing then takes a few seconds longer.
- **Extra copies**: **Add a place for copies…** — a USB drive, an external SSD, a folder on another computer
  (`\\PC-NAME\Backups`) or a cloud folder such as OneDrive (the cloud program uploads it). Every copy is checked. A
  disconnected drive is shown as a failed copy in the history and on the dashboard; the main backup is still made.
- **Password protection**: tick it and type a backup password twice (at least 8 characters). **Write it down**: a
  protected backup cannot be restored on another computer without it, and support cannot recover it.
- Press **Save backup settings**.

**Backups while the program is closed** (optional): **Set up in Windows** adds a Windows scheduled task that makes the
automatic backup at its time even when the program is closed. It works only while the computer is switched on and you
are signed in to Windows — never while the computer is off or asleep. **Remove from Windows** takes it away.

**Backup history** lists every backup, copy and failure, newest first, with its size and result.

### Restoring a backup (Owner, Administrator)

Restoring replaces **all** current data with the backup. Close the program on every other computer first.

1. **Choose a backup file…** (or **Restore…** next to a backup in the history). Type the backup password if asked.
2. **Check this backup**: the program checks the file without changing anything and shows what it holds (date,
   products, customers, sales, accounting entries) and a list of checks.
3. Type your own password and the word **RESTORE**, press **Restore this backup** and confirm.
4. A copy of the current data is saved first (folder *Before restore*), then the backup is restored and checked. If
   anything is wrong the old data is put back. The program restarts; sign in as usual.

What to do after Windows was reinstalled, a drive failed, on a new computer, with damaged data or after a mistake:
see *If something goes wrong* on the same page, or the Backup and Recovery Guide.

## 9. Audit Logs (Administrator, Manager)

A permanent list of sign-ins, failed sign-ins, user and permission changes, product, price and cost changes,
approvals, stock adjustments, sales, returns, expenses, payments, vouchers, settings changes, backups and restores,
newest first, in Pakistan time, described in plain words (e.g. *Signed in*, *Backup created*). Type in the search box
and press **Enter** (the search also looks in reasons and approving managers), or choose an activity in the
**activity** list to see only that kind. **Clear filters** shows everything again.

Click an entry to see it in full below the list: where it happened (branch, counter, computer), the record it
concerns, the values **before** and **after** the change, the **reason** and the manager who **approved** it, and its
event ID. People who may not see purchase costs see "(hidden: purchase cost)" in place of a cost.
Passwords, PINs and other secrets are never written into the log.

Entries cannot be changed or deleted by anyone in the program. Note: someone who is an administrator of the Windows
computer can still copy or replace the data files themselves; keep staff on standard Windows accounts (see
the Administrator Manual).

## 10. Help and Support

Press **F1**, or the **?** at the top. The page has four tabs.

**How to** explains the daily tasks step by step: creating a product, article numbers, shoe sizes, purchasing, selling,
exchanges, expenses, profit, reports, users, closing the shift, backing up, restoring, and the keyboard shortcuts. Type
a word in **Search the help**; common Roman Urdu words work too (*wapsi*, *munafa*, *kharcha*). The button under the
steps opens the page they are about. The help is part of the program and needs no internet.

**Contact support** shows the developer (**Apex Integrated Services (Pvt.) Ltd.**) and **Software Support WhatsApp:
0371 2218055**.

- **Contact Support** opens `https://wa.me/923712218055` in your web browser, only when you press it. With **Start with a
  prepared message** ticked, WhatsApp shows the message you see on the page. You can change it, and nothing is sent until
  you press Send in WhatsApp. No shop or customer information is added.
- **State of the program** shows the version, the database and its size, the last backup, the licence, the free disk space
  and the devices. A triangle marks what needs attention.
- **Save support file…** (Owner, Administrator, Manager) saves a zip file for support where you choose. It holds that state
  and the list of program errors. Passwords, customers, suppliers, staff names, sales and amounts are left out; **See what
  it says** shows the text first. The program never sends it: you do, if you want to. Do not send the full log files from
  the log folder, because they can contain names from your shop.

### Updates (Owner, Administrator)

The **Updates** tab shows the installed version.

With internet, updates work much like on a phone:

1. Once a day the program looks for a new version and downloads it (about 120 MB) in the background. Selling goes on.
2. A line at the top says that the version is ready: **Update now**, **What is new** or **Later**. *Later* hides it until the
   next sign-in. Nothing is ever installed without you.
3. After **Update now** and your confirmation the program makes a backup, checks the setup file and closes. Answer **Yes** when
   Windows asks for permission. A window shows the progress, then the program opens again and says whether the update worked.

Do it when no customer is waiting. Switch **Download new versions by themselves** off when the internet is paid by the
megabyte; **Check for updates** then looks when you want. Nothing about your shop is sent.

Without internet: press **Install from a file…** and choose the `.apexupdate` file from support (keep the setup file in the
same folder), read **What is new**, then press **Update now**.

A file that was changed or does not come from Apex Integrated Services is refused. If the backup or a check fails,
nothing is installed. If setup does not finish, you go on with the version you have.

A counter of a shop server has no Updates tab: the person who looks after the server updates the server first, then the
counters.

### Licence

The **About and licence** tab shows the state of the licence. The program needs a licence from Apex Integrated Services. A
**perpetual** licence never ends; others show their last day.

- A new installation can be used for **14 days** without a licence (*Evaluation*).
- The Owner or an Administrator presses **Copy activation request** and pastes it into a WhatsApp message or e-mail to
  Apex Integrated Services. The page shows everything the request contains; the program itself sends nothing.
- When the licence file (`.apexlic`) arrives, press **Install licence file…** and choose it. A file that was changed
  or is meant for another installation is refused.
- A reminder appears at the top of every page 30 days before the licence ends, and during the grace period after it.
- If the licence and its grace period end, **nothing is deleted or locked**: everything can still be looked up,
  printed, exported and backed up, but nothing new (sales, stock, payments) can be saved until a renewal is installed.
- On a new computer, restore a backup and the licence comes with it. Installing on a new computer without the old data
  needs a replacement licence: send the new computer's activation request.

## 11. If something goes wrong

Messages say what happened and what to do, for example:

- *The server cannot be reached. Nothing was saved* (counters of a shop server only) → check the network cable or
  Wi-Fi and that the server computer is on, then press the button again. A bill stays on the screen.
- *… may or may not have been saved. Try again: a sale or payment is never posted twice* → simply press the same
  button again when the server is back; the bill or payment is posted once at most.

- *There is not enough free space on the disk* → empty the Recycle Bin or move old files to a USB drive, then
  try again.
- *The data is busy with another task* → wait a few seconds and try again.
- *Windows did not allow access to that folder or file* → choose another folder (a USB drive may be read-only).
- *The folder or drive could not be found* → check that the USB drive is plugged in.
- *The data file could not be read* → do not delete anything; contact support so the data can be restored from a
  backup.

If the message continues, contact support with the exact words of the message.

## 12. Several counters with a shop server (optional)

Most shops need none of this: one computer works on its own. A shop with several billing counters can have one
**shop server** (set up by the support team, see the Administrator Manual) that keeps the stock, customers and accounts
for all counters. Each counter then works through the server; nothing is kept in a separate database on the
counter.

- **Server connection** (link at the bottom of the sign-in window, or on the first setup step): choose **Counter of
  the shop server**, type the server's address (for example `shop-server:5443`) and press **Test connection**. If
  the server uses its own certificate, a fingerprint appears: compare it with the one written down when the server
  was installed, and tick the box only if they are the same. **Save and restart**. Choosing **Work on its own** goes
  back to this computer's own database.
- **Counters and Computers** (Advanced menu; Owner and Administrator change it, others with Settings access can
  look): the shop's billing counters and the computers that use them. **Use this computer for the counter**
  registers the computer you are on; **Add counter**, **Rename** and **Switch on or off** manage counters; a
  computer can be moved to another counter or switched off (it can no longer work as a counter, and whoever was
  signed in there is signed out). The first counter is registered by itself when the owner first signs in.
- The status bar shows **Shop server connected** or **Shop server not reachable**, checked every 30 seconds.
- **If the server cannot be reached** while you complete a bill, nothing is posted, a message says so, and the bill
  stays on the screen. It is also kept on the counter: if the program is closed, it offers the bill again the next
  time (**Put it back** or **Throw it away**). Press **Complete** again once the server is back. The bill is posted
  once at most.
- **Backups** are made on the server. **Back up now** works from any counter with backup rights; restoring is done
  on the server by the support team.
