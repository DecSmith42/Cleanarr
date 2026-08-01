namespace Cleanarr.E2E.Tests.Infrastructure;

/// <summary>
///     Raised when a browser session observed console errors, uncaught page errors, failed requests, or
///     error-status responses that the test did not explicitly expect. These are treated as defects, not
///     noise: a page that logs an error or fails to load one of its own assets is broken for a user.
/// </summary>
public sealed class E2EDiagnosticsException : Exception
{
    /// <summary>Creates the exception from a finished session's outcome.</summary>
    public E2EDiagnosticsException(SessionOutcome outcome) : base(BuildMessage(outcome))
    {
        ArtifactDirectory = outcome?.ArtifactDirectory ?? string.Empty;
    }

    /// <summary>Creates the exception with an explicit message.</summary>
    public E2EDiagnosticsException(string message) : base(message)
    {
        ArtifactDirectory = string.Empty;
    }

    /// <summary>Creates the exception with an explicit message and inner exception.</summary>
    public E2EDiagnosticsException(string message, Exception innerException) : base(message, innerException)
    {
        ArtifactDirectory = string.Empty;
    }

    /// <summary>Creates an empty exception.</summary>
    public E2EDiagnosticsException() : this("The browser session reported unexpected diagnostics.") { }

    /// <summary>Where the failing session's artifacts were written.</summary>
    public string ArtifactDirectory { get; }

    private static string BuildMessage(SessionOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        return $"The browser session reported unexpected diagnostics.{Environment.NewLine}" +
               $"{outcome.Description}{Environment.NewLine}" +
               $"Artifacts: {outcome.ArtifactDirectory}";
    }
}
