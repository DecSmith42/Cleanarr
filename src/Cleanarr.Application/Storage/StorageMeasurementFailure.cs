using System.Security;

namespace Cleanarr.Application.Storage;

/// <summary>
///     Recognises the exceptions a storage measurement raises when the configured volume cannot be measured, such as
///     a missing, unmounted, unreadable, or invalid path. Callers withhold recommendations for these and let anything
///     else, including cancellation and programming errors, propagate.
/// </summary>
internal static class StorageMeasurementFailure
{
    public static bool IsMeasurementFailure(Exception exception) =>
        exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or ArgumentException
            or SecurityException;
}
