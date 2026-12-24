using Apex.SolePOS.Domain.SystemData;

namespace Apex.SolePOS.Application.Licensing;

public enum LicenseState
{
    /// <summary>This build does not use licensing (an authorised perpetual deployment).</summary>
    NotRequired = 0,

    /// <summary>No licence yet: the built-in evaluation period is running.</summary>
    Evaluation = 1,

    /// <summary>A valid licence.</summary>
    Active = 2,

    /// <summary>A valid licence that ends within <see cref="LicenseEvaluator.WarningDays"/> days.</summary>
    ExpiringSoon = 3,

    /// <summary>Expired, inside the licence's grace period: everything still works.</summary>
    GracePeriod = 4,

    /// <summary>Expired after the grace period: read-only.</summary>
    Expired = 5,

    /// <summary>No licence and the evaluation period is over: read-only.</summary>
    EvaluationEnded = 6,

    /// <summary>The installed licence cannot be used here (another installation, or the file was changed): read-only.</summary>
    Invalid = 7,
}

/// <summary>Where this installation stands, in plain words.</summary>
public sealed record LicenseStatus(
    LicenseState State,
    string Title,
    string Message,
    DateOnly? EndsOn,
    int? DaysLeft,
    LicenseDocument? License)
{
    /// <summary>Records can be viewed, printed, exported and backed up, but nothing new is saved.</summary>
    public bool IsReadOnly => State is LicenseState.Expired or LicenseState.EvaluationEnded or LicenseState.Invalid;

    /// <summary>Something the owner should act on soon (shown as a banner).</summary>
    public bool NeedsAttention => State is LicenseState.ExpiringSoon or LicenseState.GracePeriod or LicenseState.Evaluation || IsReadOnly;

    public static LicenseStatus NotRequired(string reason) =>
        new(LicenseState.NotRequired, "Authorised perpetual licence", reason, null, null, null);
}

/// <summary>Works out the licence state from the licence (if any), this installation and today's date. Pure.</summary>
public static class LicenseEvaluator
{
    /// <summary>Days of use before a licence is needed, counted from the day the shop was set up.</summary>
    public const int EvaluationDays = 14;

    /// <summary>A licence that ends within this many days shows a reminder.</summary>
    public const int WarningDays = 30;

    public const string ReadOnlyHint = "Records can still be viewed, printed, exported and backed up; nothing new can be saved until a licence is installed (Help and Support → Licence).";

    /// <param name="license">The verified active licence, or null when none is installed.</param>
    /// <param name="problem">Why the installed licence could not be verified, or null.</param>
    /// <param name="setUpOn">The day the shop was set up (start of the evaluation).</param>
    public static LicenseStatus Evaluate(LicenseDocument? license, string? problem, Guid installationId, DateOnly today, DateOnly setUpOn)
    {
        if (problem is not null)
        {
            return new LicenseStatus(LicenseState.Invalid, "Licence not valid", problem + " " + ReadOnlyHint, null, null, null);
        }

        if (license is null)
        {
            var end = setUpOn.AddDays(EvaluationDays);
            var left = end.DayNumber - today.DayNumber;
            return left > 0
                ? new LicenseStatus(LicenseState.Evaluation, "Evaluation",
                    $"No licence is installed yet. The program can be used for {Days(left)} more; ask Apex Integrated Services for a licence.", end, left, null)
                : new LicenseStatus(LicenseState.EvaluationEnded, "Evaluation ended",
                    $"The evaluation period ended on {end:dd-MMM-yyyy}. " + ReadOnlyHint, end, 0, null);
        }

        if (license.InstallationId != installationId)
        {
            return new LicenseStatus(LicenseState.Invalid, "Licence not valid",
                "The installed licence is for another installation of the program. Send the activation request to Apex Integrated Services for a replacement licence. " + ReadOnlyHint,
                null, null, license);
        }

        if (license.ExpiresOn is not { } expires)
        {
            return new LicenseStatus(LicenseState.Active, "Licensed", $"{Describe(license)}, licensed to {license.Customer}.", null, null, license);
        }

        var daysLeft = expires.DayNumber - today.DayNumber;
        if (daysLeft >= 0)
        {
            return daysLeft < WarningDays
                ? new LicenseStatus(LicenseState.ExpiringSoon, "Licence ends soon",
                    $"{Describe(license)} ends on {expires:dd-MMM-yyyy} ({Days(daysLeft + 1)} left, including today). Ask Apex Integrated Services to renew it.",
                    expires, daysLeft, license)
                : new LicenseStatus(LicenseState.Active, "Licensed", $"{Describe(license)}, licensed to {license.Customer}, valid until {expires:dd-MMM-yyyy}.",
                    expires, daysLeft, license);
        }

        var graceEnd = expires.AddDays(license.GraceDays);
        var graceLeft = graceEnd.DayNumber - today.DayNumber;
        return graceLeft >= 0
            ? new LicenseStatus(LicenseState.GracePeriod, "Licence expired (grace period)",
                $"{Describe(license)} ended on {expires:dd-MMM-yyyy}. Everything keeps working until {graceEnd:dd-MMM-yyyy} ({Days(graceLeft + 1)} left, including today); renew it before then.",
                graceEnd, graceLeft, license)
            : new LicenseStatus(LicenseState.Expired, "Licence expired",
                $"{Describe(license)} ended on {expires:dd-MMM-yyyy}" + (license.GraceDays > 0 ? $" and its grace period on {graceEnd:dd-MMM-yyyy}. " : ". ") + ReadOnlyHint,
                graceEnd, 0, license);
    }

    /// <summary>The last day on which posting is allowed, or null when it never stops (UTC-free: a shop day).</summary>
    public static DateOnly? LastWritableDay(LicenseStatus status) => status.State switch
    {
        LicenseState.NotRequired or LicenseState.Active when status.EndsOn is null => null,
        LicenseState.Evaluation => status.EndsOn!.Value.AddDays(-1),
        LicenseState.Active or LicenseState.ExpiringSoon => status.License!.ExpiresOn!.Value.AddDays(status.License.GraceDays),
        LicenseState.GracePeriod => status.EndsOn,
        _ => DateOnly.MinValue,
    };

    public static string Describe(LicenseDocument license) => $"{TypeName(license.Type)} licence ({ScopeName(license.Scope)})";

    public static string TypeName(LicenseType type) => type switch
    {
        LicenseType.Trial => "Trial",
        LicenseType.Annual => "Annual",
        _ => "Perpetual",
    };

    public static string ScopeName(LicenseScope scope) => scope switch
    {
        LicenseScope.SinglePc => "single PC",
        LicenseScope.MultipleTerminals => "multiple counters",
        _ => "multi-branch",
    };

    private static string Days(int days) => days == 1 ? "1 day" : $"{days} days";
}
