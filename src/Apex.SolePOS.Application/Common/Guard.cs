using Apex.SolePOS.Domain.Common;

namespace Apex.SolePOS.Application.Common;

internal static class Guard
{
    /// <summary>Runs a domain constructor or method and reports rule violations as validation errors.</summary>
    public static T Domain<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (DomainException ex)
        {
            throw new AppValidationException(ex.Message, ex);
        }
    }

    public static void Domain(Action action)
    {
        try
        {
            action();
        }
        catch (DomainException ex)
        {
            throw new AppValidationException(ex.Message, ex);
        }
    }
}
