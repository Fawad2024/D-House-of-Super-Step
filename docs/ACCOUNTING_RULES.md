# Accounting Rules

These rules govern every phase that touches money or stock. Items marked **(decide)** need confirmation from the
business owner before the relevant phase is built.

## 1. Money

- Type: `decimal` in code and exact storage in the database. Never `float`/`double`.
- Currency: PKR only. Amounts are kept to 2 decimal places (paisa); unit costs to 4 decimal places.
- Rounding: half away from zero (`Money.Round`). Round each line amount, then sum the rounded lines.
- Allocation (bill discounts, freight, landed cost): `Money.Allocate` (largest remainder) so allocated parts always
  add up exactly to the total.
- Cash rounding to the nearest rupee on receipts **(decide)**: if used, post the difference to a "Rounding" account.

## 2. Immutability and corrections

- Posted documents (sales, returns, receipts of goods, payments, expenses, journal entries, stock movements) are never
  edited or deleted.
- A mistake is corrected with a **reversal** (an equal and opposite document referencing the original), then a new
  correct document if needed. Both remain visible in reports and the audit log.
- Drafts (unposted documents) may be edited or discarded; they have no ledger effect.
- Ledgers (`StockMovements`, `JournalLines`) are append-only and protected by database triggers.

## 3. Transactions and duplicates

- Posting a document writes the document, its stock movements, its journal entry and its audit entry in **one database
  transaction**. Either everything is saved or nothing is.
- Each sale/payment carries a client-generated idempotency key with a unique index, so a retried or double-clicked
  post cannot create a second record.
- Document numbers are assigned inside the posting transaction from a per-type sequence (no gaps, no duplicates).

## 4. Double entry

- Every financial event produces a journal entry whose debit total equals its credit total (checked in code and by a
  database constraint on posting).
- The complete chart of accounts is below.

### Posting rules

| Event | Debit | Credit |
|---|---|---|
| Cash sale | Cash / Bank / Wallet | Sales (net of discount); Sales Tax Payable |
| — cost of the sale | Cost of Goods Sold | Inventory |
| Credit sale | Accounts Receivable | Sales; Sales Tax Payable (+ COGS / Inventory) |
| Customer return | Sales Returns; Sales Tax Payable | Cash / Accounts Receivable (+ Inventory / COGS at original cost) |
| Size exchange (same price) | Inventory (returned item) | Inventory (issued item) — no revenue effect; price difference handled as a sale or refund |
| Goods received from supplier | see Purchasing journals below | |
| Purchase return | see Purchasing journals below | |
| Supplier payment | see Purchasing journals below | |
| Expense | see Expense journals below | |
| Stock count shortage | Inventory losses | Inventory |
| Owner withdrawal / contribution | see Expense journals below | |

### Stock journals (implemented in Prompt 07)

Every stock movement that changes the value of stock posts a balanced journal entry (`JV-` number) in the same
database transaction as its ledger rows. The system accounts are reference data, created at setup and on upgrade
(`SystemAccountSeeder`): **1300 Inventory**, **1310 Goods in transit**, **3900 Opening balance equity**,
**5200 Stock adjustments**.

| Stock event | Debit | Credit |
|---|---|---|
| Opening stock (also posted once at start-up for opening stock entered before Prompt 07) | 1300 Inventory | 3900 Opening balance equity |
| Found / positive correction or count | 1300 Inventory | 5200 Stock adjustments |
| Missing / damaged written off / given as sample / negative correction or count | 5200 Stock adjustments | 1300 Inventory |
| Good → damaged, damaged → repaired | — (stays in 1300; only the kind of stock changes) | — |
| Transfer dispatched | 1310 Goods in transit | 1300 Inventory (source) |
| Transfer received | 1300 Inventory (destination) | 1310 Goods in transit |
| Transfer completed short (pieces never arrived) | 5200 Stock adjustments | 1310 Goods in transit |

A branch transfer posts the dispatch journal on the sending branch and the receipt journal on the receiving branch.
The reconciliation (Reports → Stock reconciliation) checks that 1300 equals the value of all stock and 1310 the value
on the way.

### Purchasing journals (implemented in Prompt 08)

Accounts added as reference data: **1000 Cash in shop**, **1100 Bank**, **1120 Mobile wallets**, **2000 Suppliers**
(accounts payable), **2150 Goods received not billed**, **5100 Purchase price differences**. The payment methods
(Cash, Bank transfer, Cheque, JazzCash, Easypaisa) are reference data linked to 1000, 1100 or 1120.

| Purchasing event | Debit | Credit |
|---|---|---|
| Goods receipt `GRN-` (stock in at landed cost) | 1300 Inventory | 2150 Goods received not billed |
| Supplier bill `PI-` | 2150 (value of the receipts it covers) | 2000 Suppliers (bill total); any difference → 5100 |
| Supplier payment `SP-` | 2000 Suppliers | 1000 / 1100 / 1120 (by payment method) |
| Purchase return `PR-` | 2000 Suppliers (supplier's credit) | 1300 Inventory (average cost); difference → 5100 |
| Supplier opening balance (owed) | 3900 Opening balance equity | 2000 Suppliers (an advance is the reverse) |

A direct purchase posts the goods receipt, the bill and (when something is paid) the payment in one database
transaction, so 2150 nets to zero. **Only goods receipts add stock**: a bill links to its receipts through
`PurchaseInvoiceReceipts` (each receipt billed once), so receiving and billing can never add stock twice.

**Landed cost.** The discount, freight and tax entered with the goods are spread over the lines by value (by pieces
when every price is zero) with `Money.Allocate`, so the lines add up exactly; each size/colour enters stock at its
landed cost per piece. Freight or discount that appears only on a bill entered later goes to 5100.

**Supplier ledger.** Every bill, payment, return and opening balance also writes one append-only
`SupplierLedgerEntries` row (credit adds to what is owed, debit reduces it; a negative balance is an advance). The
supplier ledgers together equal account 2000. Payments and returns made for one bill settle that bill first; the rest
settles the oldest due dates first, which drives "open bills", "overdue" and the ageing (not due, 1–30, 31–60, 61–90,
over 90 days after the due date). The due date is the bill date plus the supplier's payment terms unless typed.

### Sales journals (implemented in Prompt 09)

Accounts added as reference data: **1200 Customers** (receivable), **2200 Sales tax payable**, **2300 Gift cards**
(liability), **4000 Sales**, **5000 Cost of goods sold**. The ways of paying are reference data with an account and a
use (till, suppliers or both): Cash 1000; Debit card, Credit card, Bank transfer, Raast 1100; Easypaisa, JazzCash
1120; Customer credit 1200; Gift card 2300; Cheque 1100 (suppliers only).

| Sale `DH-…` (one entry per sale) | Debit | Credit |
|---|---|---|
| Each payment (cash after the change given) | 1000 / 1100 / 1120 / 1200 / 2300 by way of paying | 4000 Sales (grand total) |
| Sales tax inside the prices | 4000 Sales | 2200 Sales tax payable |
| Cost of the pieces sold (average cost at the moment of sale) | 5000 Cost of goods sold | 1300 Inventory |

- **Discounts** reduce the sale: 4000 receives the total after item and bill discounts. The bill discount is spread
  over the items by value with `Money.Allocate` (`SaleLines.BillDiscountShare`), so each item's net amount and tax are
  exact and add up to the bill.
- **Offers** (Prompt 15) are sales discounts like the others: no separate account; 4000 receives what the customer pays. Order
  on every bill: the shop's offers, the cashier's discount on an item, the cashier's discount on the bill, the membership
  discount. Each offer's part of each line is kept in `SalePromotions` and their sum in `SaleLines.PromotionAmount`.
  "Buy one get one", bundles and bill offers are spread by value over all their pieces, so a free piece carries its share
  of the price, the tax and the profit. Percentages are rounded to whole rupees.
- A **return** gives back the piece's share of the net amount, whatever offers run that day. In an **exchange** for the same
  article at the same list price the new piece keeps that amount ("Same price as on DH-…"), so nothing is paid or given back.
- **Tax** is worked out per item inside the price after its discounts: `net × rate ÷ (100 + rate)`, rounded per line
  and stored. The rate comes from the article's tax category (none = no tax).
- **Change**: only cash can be more than the bill; the change reduces the cash debited, so the entry balances.
- **Historical cost**: each sale item stores the average cost per piece at the moment of sale (`SaleLines.UnitCost`),
  and the stock ledger stores the value taken out; profit reports use these and never today's cost.
- **Credit**: the part put on the customer's account is a 1200 debit. It is allowed only for a chosen customer within
  their credit limit (balance = credit taken on completed sales − customer payments received).
- **Gift cards**: redeeming debits 2300 and lowers the card's balance (append-only `GiftCardTransactions`) in the same
  transaction.
- Everything above, the stock movement and the audit entry are one database transaction; nothing is saved when any
  check fails. A completed sale is never changed or deleted (database triggers); corrections are returns (phase 8).

### Loyalty points (implemented in Prompt 14)

Accounts added as reference data: **2320 Loyalty points** (liability: what the points customers can still use are worth)
and **6065 Loyalty points given** (marketing expense). "Loyalty points" is a way of paying at the till with account 2320.

| Event (`LoyaltyTransactions`) | Debit | Credit |
|---|---|---|
| Points earned with a sale | 6065 | 2320 |
| Points used on a bill | 2320 (a payment of the sale) | 4000 / 4010 with the whole sale |
| Earned points taken back for returned items | 2320 | 6065 |
| Used points given back for returned items | 4100 and 2200 with the return | 2320 instead of money |
| Points expired | 2320 | 6065 |
| Points corrected by hand | 6065 (added) / 2320 (taken off) | 2320 / 6065 |
| The owner changes what a point is worth | the difference for all points: 6065 or 2320 | 2320 or 6065 |

- **A membership or VIP discount** is a discount like any other: 4000 receives the total after it. It is spread over the
  items with the bill discount, so returns give back what was really paid.
- **Points never become cash.** A return first gives back the points that paid for the items; only the rest is money or
  customer credit.
- **Receipts and messages** post nothing.

### Return and exchange journals (implemented in Prompt 10)

Accounts added as reference data: **2310 Exchange credit** (liability: the value of returned items paying for new
ones) and **4100 Sales returns** (contra-income). The way of paying "Exchange credit" (account 2310) is used only by
exchanges and is never offered at the till.

| Return `SR-…` (one entry per return) | Debit | Credit |
|---|---|---|
| Value of the pieces back, less their tax | 4100 Sales returns | — |
| Tax of the pieces back | 2200 Sales tax payable | — |
| Money paid back | — | 1000 / 1100 / 1120 by way of paying back |
| Customer credit | — | 1200 Customers (the customer's balance goes down, or becomes credit in hand) |
| Value used by an exchange's new items | — | 2310 Exchange credit |
| Cost of the pieces back (the sale's own `UnitCost`) | 1300 Inventory | 5000 Cost of goods sold |

- **The original sale is never touched.** Its invoice, its 4000 Sales entry and its stock-out stay as they were; the
  return reverses them in its own entry. Gross sales less 4100 gives net sales.
- **Value of returned pieces** = their share of the item's net amount (after item and bill discounts): `net × pieces
  ÷ sold`, rounded to the paisa, with the last pieces taking exactly what is left (`SaleReturnLine.Share`). The tax is
  shared the same way. The return can never be worth more than the customer paid for those pieces.
- **Cost** is the cost per piece stored on the sale line at the moment of sale, not today's average: the 5000 / 1300
  reversal undoes exactly what the sale posted. Good pieces go back into saleable stock at that cost; damaged and
  faulty pieces go into damaged stock (same value, never sold) of the location chosen in the return policy.
- **Exchange** = return + new sale in one transaction. The return credits 2310 with the value used; the new sale
  (`DH-…`) is paid partly with "Exchange credit", debiting 2310, so 2310 is always back to zero. A dearer exchange adds
  the customer's payment to the new sale (change worked out as at the till); a cheaper one pays the rest back through
  the return (money or customer credit). An `Exchanges` record (`EX-…`) links the return, the new sale and the
  difference.
- **Money back** is limited to the money received for the sale (payments other than customer account and gift card,
  less change, less earlier money refunds), and across an exchange chain to the money really paid into it, so items
  bought on account are never paid out in cash. Customer credit has no such limit (it only reduces what is owed or
  becomes credit to spend).
- **Customer balances** = credit taken on sales − customer payments − customer credit given on returns. A negative
  balance is credit in hand, usable at the till with "Customer credit".

### Cash drawer journals (implemented in Prompt 11)

Each cash entry of a shift posts one entry of its own; a correction is the reversing entry. Cash sales and cash
refunds are already in the sales and return journals and are never posted again here.

| Cash entry | Debit | Credit |
|---|---|---|
| Cash added by the owner | 1000 Cash in shop | 3000 Owner's capital |
| Cash taken out by the owner | 3100 Owner's drawings | 1000 |
| Other cash received | 1000 | 4200 Other income |
| Till expense without a category (entered by a cashier on the Cash page) | 5300 Cash expenses | 1000 |
| Petty cash given out | 1010 Petty cash | 1000 |
| Bank deposit | 1100 Bank | 1000 |
| Count differs from the expected cash (opening or closing) | 5400 Cash shortages (short) / 1000 (over) | 1000 (short) / 5400 (over) |

### Expense journals (implemented in Prompt 12)

Every expense category has its own account in the operating-expense group (6000 Shop rent, 6010 Electricity, … 6190
Miscellaneous); a category the shop adds gets the next free account. An expense is numbered `EXP-…` and posts one
balanced entry in the transaction that saves it.

| Event | Debit | Credit |
|---|---|---|
| Expense paid now | 6xxx category | 1000 drawer / 1010 petty cash / 1100 bank / 1120 wallet, by way of paying |
| Expense paid by the owner from their own pocket | 6xxx category | 3000 Owner's capital |
| Bill not paid yet | 6xxx category | 2050 Expenses payable |
| That bill is paid later | 2050 | the money account |
| Reversal (a new `EXP-…` voucher, approved) | 1000 / 1010 / 1100 / 1120 / 3000 / 2050 | 6xxx category |
| Reversal of a drawer expense whose shift is closed, no cash put back (only the entry was wrong) | 5400 Cash shortages | 6xxx category |
| Owner takes money out (not from the drawer) | 3100 Owner's drawings | 1010 / 1100 / 1120 |
| Owner puts money in (not into the drawer) | 1010 / 1100 / 1120 | 3000 Owner's capital |

- **What is not an expense.** Stock bought (1300), freight included in the cost of stock (1300, through the goods
  receipt), payments to suppliers (2000) and the owner's drawings and capital (3100 / 3000) are posted by their own
  services to balance-sheet accounts and can never be chosen as an expense category. The report "Where the money went"
  shows them side by side, apart from operating expenses. The category *Freight* (6050) is for carriage that does not
  belong to a purchase (e.g. sending goods to a customer); the form says so.
- **Date.** The entry has the expense date. Payments of bills have the day they were paid; reversals the day they were
  approved, so a finished day keeps its figures.
- **Drawer cash** is only possible in an open shift on this computer, dated today. The expense creates the linked cash
  entry of the shift, so the expected cash falls by the same amount; only the expense posts to the accounts.
- **Regular expenses never post by themselves.** A due date is a reminder: entering it creates one normal expense,
  skipping it none, and each due date can be used once (unique index on expense + due date).
- **Budgets** are plans and never post anything.

### Salaries and commission (implemented in Prompt 16)

Each is one expense (`EXP-…`) with the entries above; `EmployeePays` says for whom and which month it was.

| Event | Debit | Credit |
|---|---|---|
| Salary recorded, paid now | 6020 Employee salaries | the money account |
| Salary recorded, paid later | 6020 | 2050 Expenses payable |
| Commission approved, paid now or later | 6030 Employee commission | the money account / 2050 |
| Paid later | 2050 | the money account |
| Taken back (a reversing `EXP-…` voucher, with a reason) | the money account / 2050 | 6020 / 6030 |

- **Once only.** A salary can be recorded once for an employee and month. An approval takes everything earned up to the end of the
  month **less everything approved before**, so a sale is never approved twice. Both hold when two people press at the same moment.
- **Earning posts nothing.** Commission earned with a sale is kept in its own ledger. It becomes a cost when it is approved.
- **Returns** take back the commission of the returned pieces at the rate it was earned. When it was approved already, the next
  approval is lower; a minus is carried forward.
- **Date.** The last day of its month, so the month's profit is right; today when the month still runs, when it is paid at the same
  time, or when that month is closed.
- Commission is worked out on sales after all discounts and without sales tax.

### Chart of accounts (completed in Prompt 13)

The group of an account follows from its number. The shop can rename accounts and add its own, except among stock, sales,
cost of goods sold and income tax. The built-in accounts below cannot be switched off, because the program posts to them.

| Owner's list | Accounts |
|---|---|
| Cash in hand | 1000 Cash in shop, 1010 Petty cash |
| Cash at bank | 1100 Bank accounts, 1101–1119 further banks, 1120 Mobile wallets |
| Accounts receivable | 1200 Customers |
| Inventory | 1300 Inventory, 1310 Goods in transit |
| Supplier advances · Recoverable tax · Fixed assets | 1400 · 1450 · 1600 |
| Accounts payable · Accrued expenses | 2000 Suppliers · 2050 Expenses payable |
| Goods received not invoiced | 2150 |
| Tax payable | 2200 Sales tax, 2210 Income tax |
| Gift card liabilities · Loyalty points · Customer advances · Other liabilities | 2300 · 2320 · 2350 · 2310 Exchange credit, 2400 |
| Owner capital · drawings · Retained earnings | 3000 · 3100 · 3200 (and 3900 Opening balance equity) |
| Retail sales · Wholesale sales · Sales returns · Other income | 4000 · 4010 · 4100 · 4200 |
| Footwear / Accessories cost of sales | 5000 / 5010 (and 5100 Purchase price differences) |
| Inventory losses | 5200 |
| Rent, salaries, commission, electricity, transportation, marketing, packaging, internet, maintenance, other | 6000–6190 (6065 Loyalty points given), 5300, 5400 |
| Other expenses · Income tax expense | 8000 · 9000 |

### Accounting journals (implemented in Prompt 13)

| Event | Debit | Credit |
|---|---|---|
| Wholesale sale (the bill uses the wholesale price list) | as a retail sale | 4010 instead of 4000 |
| Cost of an article in a category counted as accessories | 5010 instead of 5000 | 1300 |
| Customer pays what they owe `CP-` | 1000 / 1100 / 1120 by way of paying | 1200 Customers |
| Customer balance from before the system | 1200 | 3900 (credit in hand is the reverse) |
| Amount a customer will never pay | 6140 Bad debts | 1200 |
| Gift card sold, or money added | 1000 / 1100 / 1120 | 2300 Gift cards |
| Rest of a card paid back | 2300 | 1010 / 1100 / 1120 |
| Rest of an expired card kept by the shop | 2300 | 4200 Other income |
| Payment voucher `PV-` | the accounts typed | a bank, a wallet or petty cash |
| Receipt voucher `RV-` | cash, a bank or a wallet | the accounts typed |
| Contra voucher `CV-` (between cash and banks) | where the money went | where it came from |
| Journal voucher `GV-` | the accounts typed | the accounts typed |
| Opening balances (numbered `GV-` too) | assets | liabilities; the difference → 3900 |
| Opening cash and bank balances typed at setup | 1000 / the bank | 3900 |
| Supplier payment taken back | 1000 / 1100 / 1120 | 2000 Suppliers |
| Closing a financial year | income accounts; 3200 for drawings (and for a loss) | cost and expense accounts; 3100; 3200 for a profit |

- **One entry per document.** A unique index allows each document one journal entry, so no document can be posted twice.
  Vouchers, customer entries and gift card operations also carry an idempotency key.
- **Vouchers cannot touch accounts that follow a list** (stock, customers, suppliers, gift cards, goods received,
  unpaid expenses, exchange credit). Only the page that keeps the list posts there, so the two always agree.
- **Corrections** are reversing entries with a reason. Each voucher or payment can be taken back once.
- **Reconciliation.** Accounts → Closing compares the trial balance, stock, stock on the way, customers, suppliers, gift
  cards, loyalty points, unpaid expenses and exchanges with the books. A month can only be closed when all of them agree.
- **Bank reconciliation.** Entries are ticked against the bank's statement; it can be finished only when the ticked total
  equals the statement's balance exactly. Each entry is matched once.

## 5. Inventory valuation

- Method: **moving weighted average cost** per variant (article × colour × size) and location (implemented in
  Prompt 07). The balance keeps the **value** of owned stock (good + damaged); the average is value ÷ pieces. A
  receipt adds `quantity × unit cost` to the value; an issue takes `quantity × average` (rounded to paisa), and the
  last piece out takes whatever value remains, so the value never drifts from the ledger.
- COGS for a sale = quantity × average cost at the moment of sale, stored on the stock movement (never recalculated).
- Returns go back into stock at the cost recorded on the original sale; supplier returns leave at the current average.
- Pieces on the way between locations keep the cost they left with and are valued in Goods in transit, not in stock.
- Negative stock is refused: an issue larger than what is there fails inside the posting transaction.

## 6. Profit

| Figure | Formula |
|---|---|
| Net revenue | gross sales − discounts − sales returns (all without sales tax) |
| Gross profit | net revenue − net cost of goods sold |
| Operating profit | gross profit − operating expenses |
| Profit before tax | operating profit + other income − other expenses |
| Net profit | profit before tax − income tax expense |
| Gross margin | gross profit ÷ net revenue × 100 |
| Net margin | net profit ÷ net revenue × 100 |

- The owner's example is a test: price 4,000, discount 200, historical cost 2,500 → net revenue **3,800**, gross profit
  **1,300**; with expenses of 300 the operating profit is **1,000**.
- With no net revenue there is **no margin** (the report shows an empty cell), never an error or 0 %.
- **Discounts are not counted twice.** The journal holds sales after discount. Gross sales on a report are those sales plus
  the discounts stored on the bills (without their tax); the discounts are then taken off again, so net revenue always
  equals 4000 + 4010 − 4100.
- Every figure is read from the posted journal; the discounts are the only part read from the bills.
- **Product reports show gross profit only.** Rent, salaries and other shop costs are not shared out to articles, sizes,
  colours, categories or brands, so no product figure is called net profit.

## 7. Tax

Set up in **Tax and FBR** (Prompt 22). There is no built-in or universal rate: every rate is typed by the accountant.

- **Who charges tax.** Only a business whose Business details say *Registered for sales tax* (with NTN and STRN). Any other
  status charges no tax, even if articles have a tax group.
- **Tax groups** (e.g. "Footwear 18%"). Each has a rate, says whether shelf prices **include** the tax or have it **added on
  top**, or is **exempt** (no tax at all). An article gets its group from the product form or for a whole category at once;
  an article without a group carries no tax. Switched-off groups charge nothing.
- **Effective dates.** A new rate is added from a date (today or later); the old rate stays for the days before. Rates are
  never changed or removed (append-only table). Each sale line keeps its rate, group and amount, so old sales never change.
- **Inclusive:** tax = price × rate / (100 + rate). **Exclusive:** tax = price × rate / 100, added to the bill.
- **Rounding policy:** per item (default: each line rounded to 2 decimals) or once for the whole bill (shared back over the
  lines so they add up exactly).
- **Discount treatment:** tax on the price after discounts (default), or on the full price before discounts. Inside the
  price, the tax is never more than what the customer paid.
- **Returns** give back the tax of the original sale for the returned pieces, in proportion (journals as in section 4).
- **Tax report** (Reports › Sales › Tax): per group and rate: taxable sales and tax, returns and tax given back, and the
  net amounts; zero-rated, exempt and untaxed sales are listed apart.
- Sales tax is a liability (2200), never revenue; amounts are stored per line and never re-derived from totals later.
- **FBR** reporting is an optional module that is **off**. See section 7a.

## 7a. FBR invoice reporting (optional, off)

- Settings in Tax and FBR › FBR setup: required by law (yes/no), registration confirmed, requirements verified, the name
  and version of the official API document, POS ID, address (https only) and the credential (encrypted, never shown).
- Going live needs all five conditions in the checklist. Changing the connection while live is refused: switch off, test,
  switch on again.
- When live, each posted sale and return is put in a queue **in the same transaction** as the posting, once per document
  (unique). A background sender reports them; an answer without an FBR invoice number is not accepted; failures are retried
  after 1, 2, 4 … up to 60 minutes; refusals wait for a person to fix and **send again**. Every attempt is kept (error
  history, append-only). The FBR number is printed on reprints only once FBR gave it.
- The reconciliation report compares the sales and returns of a period with the queue: accepted, waiting, refused, not
  reported, and amounts that differ.

## 8. Day close (cash sessions)

- Implemented in Prompt 11 as **shifts** per counter: opened and closed by counting the drawer; the difference posts to
  5400 Cash shortages (journals above). Closed shifts are immutable.

## 9. Assumptions for the customer's accountant to review

Please confirm each line, or say what should be different. Nothing here has been checked by a licensed accountant yet.

| # | Assumption | Why it matters |
|---|---|---|
| 1 | **Accrual basis.** A sale counts on the day of the bill, an expense on the date typed on it, not when money moves | Profit of a month differs from the cash of that month |
| 2 | An expense counts in full on its date; nothing is spread over months (a yearly rent paid in July is July's cost) | Use a journal voucher to spread it if needed |
| 3 | **Moving weighted average** per article, colour, size and location, including landed freight, discount and purchase tax | Purchase tax becomes part of the cost. If the shop can claim it back, it must go to 1450 Recoverable tax instead |
| 4 | A returned piece comes back at the cost stored on its own sale, not at today's average | The return undoes exactly what the sale posted |
| 5 | Faulty pieces returned go into damaged stock at full cost, and become a loss (5200) only when written off | Until then, the stock value includes goods that may be worth less |
| 6 | Stock is never written down to net realisable value by itself | At year end, enter a stock adjustment for old stock worth less than its cost |
| 7 | Differences between a supplier's bill and the goods receipt (5100) are cost of goods sold of the month of the bill | They are not shared out to articles, so the product reports can differ from the statement by this amount |
| 8 | Inventory losses (5200), cash shortages (5400) and bad debts (6140) are operating expenses | They lower the operating profit, not the gross profit |
| 9 | Sales tax is taken out of (or added to) each line, and kept in 2200 until a payment voucher pays it | It is never revenue |
| 10 | Income tax is not calculated. The accountant enters it: 9000 against 2210 | Net profit equals profit before tax until then |
| 11 | **Depreciation is not calculated.** Fixed assets stay at cost in 1600 until a journal voucher lowers them | Profit is too high until depreciation is entered |
| 12 | A gift card is owed to its holder when sold and becomes a sale when used. The rest of an expired card becomes other income only when someone ends the card | Local rules on unclaimed balances may differ |
| 13 | Loyalty points are an expense (6065) and a liability (2320) at their full value on the day they are earned; points that expire lower the expense | Many points are never used, so the expense is cautious. IFRS 15 would defer part of the sale instead: the accountant decides whether the difference matters |
| 14 | Opening balances go against 3900. The accountant may move it to 3000 or 3200 with a journal voucher | The balance sheet shows 3900 on its own line until then |
| 15 | Customers with credit in hand are shown as liabilities, and suppliers paid in advance as assets. This is done on the balance sheet from their accounts; the ledger keeps one account for each | 1200 and 2000 on the trial balance are net figures |
| 16 | Drawings are never an expense and capital is never income. Closing the year moves profit and drawings to 3200 | Suits a sole owner. A partnership needs capital accounts per partner |
| 17 | The financial year starts in July unless the shop chose another month | |
| 18 | Months are closed in order, only after they have ended. The latest closed month can be opened again with a reason; a closed year cannot | Corrections to a closed year are dated in the new year |
| 19 | The cash flow statement uses the direct method: cash, petty cash, banks and wallets together | Moves between them are not shown |
| 20 | Bank accounts and the shop's cash may go below zero in the books | A minus means something was not entered, usually the opening balance |
| 21 | Card and wallet payments go to the bank or wallet at the full amount. Their fees are entered as bank charges | Until then, the books show more than the bank |
| 22 | Footwear or accessories is decided by the category, from the next sale on. Returns follow the original sale | Changing a category does not change past figures |

### Sales tax and FBR (Prompt 22)

| # | Assumption | Why it matters |
|---|---|---|
| T1 | Tax is charged only when the business is registered for sales tax; NTN and STRN come from Business details | A shop not registered must not show tax on its receipts |
| T2 | No rate is built in. The accountant creates the tax groups and rates that apply to the shop's goods | Rates on footwear, reduced rates and exemptions change with the law and the Finance Act |
| T3 | A rate change applies from the chosen date, by the shop's own date (Asia/Karachi) | A bill made just after midnight takes the new rate |
| T4 | Default: tax per line, rounded to 2 decimals, after discounts. Per bill and on the full price are options | Confirm which the shop's tax adviser wants |
| T5 | Returns give back the tax of the original bill (not today's rate) | The return undoes exactly what the sale posted |
| T6 | Exempt and zero-rated goods are shown apart in the tax report; zero-rated is a group with rate 0, exempt a group marked exempt | Returns to FBR treat them differently |
| T7 | Further tax, extra tax for unregistered buyers, withholding tax and provincial sales tax on services are not calculated | Enter them by journal voucher if they apply |
| T8 | FBR POS integration is off. It can only be switched on when registration and the requirements are confirmed, the official API documentation is recorded, credentials are stored, a connection test has passed **and** an official FBR connection has been added to the program (the program ships none) | Until then receipts are ordinary receipts, never FBR invoices; no FBR number or QR code is ever made up |
| T9 | If the shop is required by law to report in real time and reporting is not live, the till and the tax page warn that the receipts are not FBR invoices | Selling may still be unlawful for such a shop: the owner and their tax adviser decide |

Not covered: several currencies, withholding tax, payroll calculation, sharing shop costs out to products, and consolidated
accounts of several branches.
