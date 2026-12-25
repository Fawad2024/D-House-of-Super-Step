using Apex.SolePOS.Application.Navigation;

namespace Apex.SolePOS.Application.Help;

/// <summary>
/// One help topic. Text between ** and ** is the exact name of a button, field, tab or menu entry on the screen
/// (a test checks that each one exists, so the help cannot drift away from the program).
/// </summary>
/// <param name="Keywords">Other words people search for, including common Roman Urdu words.</param>
/// <param name="ModuleKey">The page the topic is about, for its "Open the page" button.</param>
public sealed record HelpArticle(string Key, string Title, string Category, string Summary, IReadOnlyList<string> Steps, IReadOnlyList<string> Notes,
    string Keywords, string? ModuleKey);

/// <summary>The help that comes with the program. It is part of the program itself, so it needs no internet.</summary>
public static class HelpCatalog
{
    public const string ShortcutsKey = "shortcuts";

    public static IReadOnlyList<HelpArticle> All { get; } =
    [
        new("create-product", "How to create a product", "Products",
            "Every shoe model is one article. You enter it once, with all its sizes and colours.",
            [
                "Open **Products** and press **Add article**.",
                "Type the article number, the name and the category.",
                "Type the purchase cost and the retail price.",
                "Under **Sizes and colours**, choose the size system, then type the colours and the sizes.",
                "Save the article. Every colour is created in every size, each with its own code.",
            ],
            [
                "Brand, supplier, material, season, wholesale price and lowest selling price are under **More details**. They are optional.",
                "A new article has no stock yet. Enter a purchase, or use **Enter opening stock** on the article's page for shoes already in the shop.",
                "A similar article? Open the existing one and press **Copy as new article**.",
            ],
            "add new article item shoe naya joota maal banana register sku", ModuleKeys.Products),

        new("article-number", "How to enter an article number", "Products",
            "The article number is how every shoe is found: when selling, buying, counting and in reports.",
            [
                "Type the number exactly as it is printed on the shoe box, for example 1056, LAD-001 or 00125.",
                "Keep zeros at the front: 00125 and 125 are two different articles.",
                "Capital and small letters do not matter: lad-001 finds LAD-001.",
                "To find an article from any page, press F3, type its number and press Enter.",
            ],
            [
                "An article number can be used only once. If the program says it exists already, open that article and add the missing sizes or colours.",
                "The supplier's own number can be different. Enter it under **More details**; it is kept apart from your article number.",
                "No scanner is needed. If you have one, scanning the barcode does the same as typing.",
            ],
            "number code box barcode scan zero leading find search raqam", ModuleKeys.Products),

        new("shoe-sizes", "How to enter shoe sizes", "Products",
            "Sizes are typed once for the article. You do not need to add them one by one.",
            [
                "In the article form, go to **Sizes and colours** and choose the size system.",
                "Type a range such as 36-41, or single sizes such as 36, 37, 37.5.",
                "For a range with half sizes, tick the half sizes box: 36, 36.5, 37 and so on are added.",
                "Type the colours with commas between them, for example Black, Beige.",
                "For bags, socks or polish, type labels such as S, M, L instead.",
            ],
            [
                "To add a size later, open the article and go to **Sizes, colours and barcodes**.",
                "A size that is no longer made can be switched off there. Its past sales stay in the reports.",
                "The stock grid shows colours down the side and sizes across the top: green is in stock, amber is low, red is finished, grey is not made.",
            ],
            "size system eu uk half colour color range naap number", ModuleKeys.Products),

        new("purchase-stock", "How to purchase stock", "Stock and purchases",
            "A purchase adds the shoes to your stock and the bill to the supplier's account at the same time.",
            [
                "Open **Purchases** and go to **New purchase**.",
                "Choose the supplier, the location the goods go into and the date, and type the supplier's bill number.",
                "Type the article number and press Enter. Type the price of one pair.",
                "Type how many pairs came in each size, then press **Put on the list**. Repeat for other colours and articles.",
                "Type any discount, freight or tax. The program spreads them over the pairs.",
                "Type the amount paid now. Leave out what is still owed: it stays on the supplier's account.",
                "Press **Enter purchase** and confirm.",
            ],
            [
                "The article is not in the program yet? Press **New article** without leaving the purchase.",
                "The same supplier bill number cannot be entered twice.",
                "A purchase is never changed afterwards. Send wrong goods back on the **Returns to supplier** tab.",
            ],
            "buy supplier bill stock in goods receive khareed kharidari maal order grn", ModuleKeys.Purchases),

        new("make-sale", "How to make a sale", "Selling",
            "You can sell with the keyboard alone. The cursor waits in the article box.",
            [
                "Open **New Sale** (in the full menu it is called **Point of Sale**).",
                "Type or scan the article number and press Enter.",
                "Choose the colour and the size. The number left in stock is shown on each.",
                "Type the quantity and press **Add to bill**. Repeat for more items.",
                "Choose how the customer pays. For cash, type the amount received: the change is shown.",
                "Press **Complete sale (F10)**.",
                "Print the receipt with F9 if it did not print by itself.",
            ],
            [
                "A shift must be open first, if the shop works with shifts. See: How to close the cashier shift.",
                "F3 chooses a customer, F4 gives a discount, F5 holds the bill and F6 brings it back.",
                "Never type a card number. For cards, type only the slip number from the card machine.",
                "If the printer fails, the sale is still saved. Print it later from **Sales History**.",
            ],
            "sell bill invoice till pos cash card customer discount bechna farokht receipt", ModuleKeys.PointOfSale),

        new("exchange", "How to process an exchange", "Selling",
            "The customer brings back a pair and takes another. The first sale is never changed.",
            [
                "Open **Returns and Exchanges**.",
                "Scan the receipt, or type the invoice number, article number or the customer's phone, and press **Find sale**.",
                "Choose the pieces brought back with + and −.",
                "Choose the condition and the reason for each piece.",
                "Choose **Exchange** and add the new article, colour and size.",
                "Take the difference from the customer, or give it back.",
                "Complete the exchange and give the customer the new receipt.",
            ],
            [
                "Good pieces go back on the shelf. Damaged and faulty pieces go to damaged stock and are not sold again.",
                "For money back without a new pair, choose **Refund** instead. A cashier needs a manager for this.",
                "The number of days for returns and exchanges is set by the owner in **Settings**.",
            ],
            "return refund change size swap wapsi tabdeel badalna money back", ModuleKeys.Returns),

        new("expenses", "How to record expenses", "Money",
            "Record rent, electricity, salaries, tea and other shop costs, so that the profit is right.",
            [
                "Open **Expenses**.",
                "Click the category, for example Electricity.",
                "Type the amount.",
                "Choose how it was paid. For a bill that is still owed, choose Not paid yet.",
                "Press **Save expense**.",
            ],
            [
                "Above the shop's limit, an expense waits until a manager or the owner approves it.",
                "Made a mistake? Open the expense and choose **Reverse this expense**, then enter it again. Nothing is deleted.",
                "Shoes bought for the shop are a purchase, not an expense.",
                "Money the owner takes home goes on the **Owner's money** tab. It is not an expense.",
            ],
            "cost rent bill electricity salary spend kharcha kiraya bijli tankhwah", ModuleKeys.Expenses),

        new("profit", "How to calculate profit", "Money",
            "The program calculates the profit from your sales, purchases and expenses. You do not add anything up yourself.",
            [
                "Sales, less the cost of the shoes that were sold, is the gross profit.",
                "Gross profit, less rent, salaries and the other shop costs, is the operating profit.",
                "Operating profit, less income tax and other items your accountant entered, is the net profit.",
                "To see it, open **Accounts**, choose the report Profit and loss and the period, and press **Show**.",
                "The owner also sees today's and this month's profit on the **Dashboard**.",
            ],
            [
                "Example: shoes sold for Rs 10,000 that cost Rs 6,500 give a gross profit of Rs 3,500. After Rs 1,500 of expenses, Rs 2,000 is left.",
                "Judge a whole month, not one day: the day the rent is entered looks like a loss.",
                "The profit is only right when the purchase costs and all expenses are entered.",
                "Reports by article, size or brand show gross profit. Rent and salaries are not in them.",
                "Only people the owner allows can see profit.",
            ],
            "profit loss gross net margin earn munafa nafa nuqsan kamai", ModuleKeys.Accounts),

        new("reports", "How to view reports", "Money",
            "Sales, stock, purchases, customers, expenses, money and staff activity are all on one page.",
            [
                "Open **Reports**.",
                "Choose a report on the left, or type part of its name in **Find a report**.",
                "Choose the dates and, if you like, an article, category or customer.",
                "Press **Show report**.",
                "Type in the search box above the report to keep only some rows, or click a column heading to sort.",
                "Save it with **Excel**, **CSV** or **PDF**, or press **Print**.",
            ],
            [
                "You see only the reports your role allows.",
                "The totals at the bottom always follow what is shown.",
            ],
            "report excel pdf print daily sales summary list hisab", ModuleKeys.Reports),

        new("create-users", "How to create users", "Staff",
            "Give every person their own username. Then the program can show who did what.",
            [
                "Open **Users and Permissions** and press **Add user**.",
                "Type the person's full name and a username.",
                "Tick a role, for example Cashier or Manager.",
                "Type a temporary password twice.",
                "Press **Create user** and tell the person their username and temporary password.",
                "At the first sign-in the person chooses their own password.",
            ],
            [
                "Somebody left? Use **Disable account**. Accounts are never deleted, so the history stays complete.",
                "Forgot the password? Select the person and use **Reset password**.",
                "What each role may do is on the **Roles and permissions** tab.",
                "Only the owner and administrators can create users.",
            ],
            "staff employee cashier manager password login account role mulazim", ModuleKeys.Users),

        new("close-shift", "How to close the cashier shift", "Selling",
            "At the end of the day, count the drawer. The program shows what should be in it.",
            [
                "Open **Cash and Shifts**.",
                "Press **Count the cash and close**.",
                "Type how many of each note you have, and the coins.",
                "Look at the difference between your count and what should be there.",
                "If there is a difference, write why. A large one needs a manager.",
                "Close the shift and print the closing report if you want it on paper.",
            ],
            [
                "At the start of the day, count the cash and press **Open shift**.",
                "Is another cashier taking over? Use **Hand over**.",
                "Enter cash you took from the drawer during the day, such as tea or a delivery, before closing. Otherwise it shows as missing.",
            ],
            "closing cash drawer count day end cashier difference galla hisab band open shift", ModuleKeys.Cash),

        new("back-up", "How to back up", "Protecting your data",
            "A backup is one file with the whole business in it. Make one at the end of every day.",
            [
                "Plug in a USB drive.",
                "Open **Backup and Restore**.",
                "Choose the folder on the USB drive with **Browse…**.",
                "Press **Back up now** and wait for the message that it was saved.",
                "Keep the USB drive away from the computer, for example at home.",
            ],
            [
                "Set up automatic backups on the same page, so that a forgotten day does not matter.",
                "Keep copies in more than one place. A backup on the same disk is lost together with the disk.",
                "If you protect backups with a password, write it down. Nobody can open the backup without it, not even support.",
                "The last backup is shown at the bottom of the window.",
            ],
            "backup copy save usb drive safe data mehfooz automatic", ModuleKeys.Backup),

        new("restore", "How to restore", "Protecting your data",
            "Restoring puts back the data of a backup. Everything entered after that backup is replaced.",
            [
                "Close the program on every other computer.",
                "Open **Backup and Restore** and press **Choose a backup file…**.",
                "Press **Check this backup**. Nothing is changed yet: you see the date and what is in it.",
                "Type your own password, and the word RESTORE.",
                "Press **Restore this backup** and confirm.",
                "The program starts again. Sign in and check your last sales.",
            ],
            [
                "The current data is saved first, in the folder Before restore. If anything goes wrong, it is put back.",
                "On a new computer: install the program, go through the first setup, then restore your backup.",
                "Not sure? Ask support before you restore.",
                "Only the owner and administrators can restore.",
            ],
            "restore recover lost data new computer old backup damaged wapas bahal", ModuleKeys.Backup),

        new(ShortcutsKey, "Keyboard shortcuts", "Using the program",
            "These keys save time. You never have to use them: every action also has a button.",
            [], [], "keys keyboard hotkey function f1 f2 f10 ctrl shortcut", null),
    ];

    public static HelpArticle? Find(string key) => All.FirstOrDefault(a => a.Key == key);
}
