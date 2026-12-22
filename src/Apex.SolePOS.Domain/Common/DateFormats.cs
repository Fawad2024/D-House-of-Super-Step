namespace Apex.SolePOS.Domain.Common;

/// <summary>
/// The date and time formats shown on screens, receipts and reports (Pakistan: day, short month name, year — 22-Dec-2026).
/// Month names are always English so dates read the same in the English and Urdu screens and on printers.
/// </summary>
public static class DateFormats
{
    public const string Date = "dd-MMM-yyyy";
    public const string DateTime = "dd-MMM-yyyy hh:mm tt";
    public const string DateTimeSeconds = "dd-MMM-yyyy hh:mm:ss tt";
    public const string DayAndTime = "dd-MMM hh:mm tt";
    public const string Month = "MMMM yyyy";
    public const string ShortMonth = "MMM-yyyy";
    public const string DayMonth = "dd-MMM";
    public const string Time = "hh:mm tt";
}
