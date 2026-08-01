using System.Text.Json;

namespace Cleanarr.Application.Television;

internal static class TvSourceFailure
{
    public static bool IsExpected(Exception exception) =>
        exception is HttpRequestException
            or IOException
            or InvalidDataException
            or InvalidOperationException
            or ArgumentException
            or OverflowException
            or OperationCanceledException
            or JsonException;
}
