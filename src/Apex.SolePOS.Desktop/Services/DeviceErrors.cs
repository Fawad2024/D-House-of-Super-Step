using System.IO;
using Apex.SolePOS.Application.Common;
using Serilog;

namespace Apex.SolePOS.Desktop.Services;

/// <summary>
/// Optional devices (printers, cash drawer, customer display) must never stop a sale: any failure while using one
/// is logged and reported in plain words, and the business carries on. Only failures the program cannot survive
/// (out of memory) are left to the global handler.
/// </summary>
public static class DeviceErrors
{
    public static bool IsDeviceFailure(Exception ex) => ex is not (OutOfMemoryException or OperationCanceledException);

    /// <summary>
    /// Runs a "test this device" button. A failure is what such a test is for, so the person reads what is wrong
    /// ("The printer … is not installed") and not the message for an unexpected error.
    /// </summary>
    public static void Test(Action useDevice)
    {
        ArgumentNullException.ThrowIfNull(useDevice);
        try
        {
            useDevice();
        }
        catch (Exception ex) when (IsDeviceFailure(ex) && ex is not AppValidationException)
        {
            Log.Warning(ex, "A device test failed");
            throw new AppValidationException(ex is IOException ? ex.Message : $"The device did not answer: {ex.Message}", ex);
        }
    }
}
