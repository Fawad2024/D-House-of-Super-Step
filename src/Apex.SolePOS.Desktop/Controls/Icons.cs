using Apex.SolePOS.Application.Navigation;

namespace Apex.SolePOS.Desktop.Controls;

/// <summary>
/// Glyphs of the Segoe Fluent Icons font (Windows 11), with the same code points in Segoe MDL2 Assets (Windows 10),
/// so icons are vector, consistent and need no image files. Use with the <c>IconFont</c> resource.
/// </summary>
public static class Icons
{
    public const string Home = "";
    public const string Cart = "";
    public const string History = "";
    public const string Return = "";
    public const string Package = "";
    public const string Tag = "";
    public const string Library = "";
    public const string Edit = "";
    public const string Switch = "";
    public const string Shop = "";
    public const string Work = "";
    public const string People = "";
    public const string Star = "";
    public const string Calculator = "";
    public const string Payment = "";
    public const string Contact = "";
    public const string Report = "";
    public const string QrCode = "";
    public const string Admin = "";
    public const string List = "";
    public const string Save = "";
    public const string Settings = "";
    public const string Help = "";
    public const string SignOut = "";
    public const string Sun = "";
    public const string Moon = "";
    public const string Search = "";
    public const string Refresh = "";
    public const string Add = "";
    public const string Clock = "";
    public const string MapPin = "";
    public const string Database = "";
    public const string Warning = "";
    public const string Info = "";
    public const string Error = "";
    public const string CheckMark = "";
    public const string Chat = "";
    public const string Keyboard = "";
    public const string Folder = "";
    public const string Close = "";
    public const string ChevronDown = "";
    public const string Lock = "";
    public const string Eye = "";
    public const string EyeHidden = "";
    public const string Key = "";
    public const string Dialpad = "";
    public const string Permissions = "";
    public const string Menu = "";
    public const string Back = "";
    public const string Checklist = "\uE9D5";
    public const string Bank = "\uE825";
    public const string Forward = "";

    /// <summary>The icon of each module in the menus.</summary>
    public static string ForModule(string key) => key switch
    {
        ModuleKeys.Dashboard => Home,
        ModuleKeys.PointOfSale => Cart,
        ModuleKeys.SalesHistory => History,
        ModuleKeys.Returns => Return,
        ModuleKeys.Cash => Bank,
        ModuleKeys.Products => Package,
        ModuleKeys.CategoriesAndBrands => Tag,
        ModuleKeys.Inventory => Library,
        ModuleKeys.StockAdjustments => Edit,
        ModuleKeys.StockTransfers => Switch,
        ModuleKeys.StockCounts => Checklist,
        ModuleKeys.Purchases => Shop,
        ModuleKeys.Suppliers => Work,
        ModuleKeys.Customers => People,
        ModuleKeys.Promotions => Star,
        ModuleKeys.Accounts => Calculator,
        ModuleKeys.Expenses => Payment,
        ModuleKeys.Employees => Contact,
        ModuleKeys.Reports => Report,
        ModuleKeys.Barcodes => QrCode,
        ModuleKeys.Tax => Checklist,
        ModuleKeys.Users => Admin,
        ModuleKeys.AuditLogs => List,
        ModuleKeys.Backup => Save,
        ModuleKeys.Counters => Database,
        ModuleKeys.Settings => Settings,
        ModuleKeys.Help => Help,
        _ => Info,
    };
}
