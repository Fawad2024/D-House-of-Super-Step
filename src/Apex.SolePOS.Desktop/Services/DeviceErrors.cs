namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// Optional devices (printers, cash drawer, customer display) must never stop a sale: any failure while using one
/// is logged and reported in plain words, and the business carries on. Only failures the program cannot survive
/// (out of memory) are left to the global handler.
/// </summary>
public static class DeviceErrors
{
    public static bool IsDeviceFailure(Exception ex) => ex is not (OutOfMemoryException or OperationCanceledException);
}
