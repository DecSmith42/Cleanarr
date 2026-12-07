namespace Cleanarr.Application.Protection;

/// <summary>
///     Runs a protection rule add, update or deactivation that an admin started, so that it is never cancelled by the
///     page that started it. Protection rules are hard vetoes revalidated before every deletion: a save cut short when
///     the admin navigates away, or the circuit closes, would leave an item the admin believes is protected open to
///     deletion. The write therefore runs on its own token, bounded only by <see cref="DefaultTimeout" />.
/// </summary>
/// <remarks>
///     A failure, a timeout included, is logged at Error and rethrown, so a page that is still open can show it and one
///     that is gone still leaves a record. A timeout is rethrown as <see cref="TimeoutException" />, never as an
///     <see cref="OperationCanceledException" /> a page could mistake for its own disposal. Logs carry the library, the
///     operation, the rule kind and identifiers and the exception type name: never a display label, which can be a
///     title or a person's name, and never exception text.
/// </remarks>
internal static class ProtectionRuleWrite
{
    /// <summary>How long a protection write may run before it is abandoned and reported as failed.</summary>
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    ///     Runs <paramref name="write" /> on a token that only <paramref name="timeout" /> cancels.
    ///     <paramref name="callerToken" /> never cancels the write; it is read only to log that a write finished after
    ///     its caller had gone.
    /// </summary>
    internal static async Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> write,
        ProtectionRuleWriteContext context,
        TimeSpan timeout,
        ILogger logger,
        CancellationToken callerToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(logger);

        using var timeoutSource = new CancellationTokenSource(timeout);

        try
        {
            var result = await write(timeoutSource.Token).ConfigureAwait(false);

            if (callerToken.IsCancellationRequested)
                logger.LogInformation(
                    "{Library} protection {Operation} for {Kind} {ExternalId} (rule {RuleId}) completed after the page that started it closed.",
                    context.Library,
                    context.Operation,
                    context.Kind,
                    context.ExternalId,
                    context.RuleId);

            return result;
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
        {
            logger.LogError(
                "{Library} protection {Operation} for {Kind} {ExternalId} (rule {RuleId}) did not finish within {TimeoutSeconds} seconds and may not have been saved.",
                context.Library,
                context.Operation,
                context.Kind,
                context.ExternalId,
                context.RuleId,
                timeout.TotalSeconds);

            throw new TimeoutException(
                $"The protection {context.Operation} did not finish within {timeout.TotalSeconds:0} seconds and may not have been saved.");
        }
        catch (Exception exception)
        {
            logger.LogError(
                "{Library} protection {Operation} for {Kind} {ExternalId} (rule {RuleId}) failed with {ExceptionType}.",
                context.Library,
                context.Operation,
                context.Kind,
                context.ExternalId,
                context.RuleId,
                exception.GetType().Name);

            throw;
        }
    }

    /// <summary>The no-result form of <see cref="RunAsync{T}" />, for a deactivation.</summary>
    internal static Task RunAsync(
        Func<CancellationToken, Task> write,
        ProtectionRuleWriteContext context,
        TimeSpan timeout,
        ILogger logger,
        CancellationToken callerToken)
    {
        ArgumentNullException.ThrowIfNull(write);

        return RunAsync(async token =>
            {
                await write(token).ConfigureAwait(false);

                return true;
            },
            context,
            timeout,
            logger,
            callerToken);
    }
}

/// <summary>
///     What a protection write log line names: identifiers only, never a display label. <see cref="RuleId" /> is
///     <see cref="Guid.Empty" /> for a rule that does not exist yet; <see cref="Kind" /> and <see cref="ExternalId" />
///     are empty for a deactivation, which knows only the rule ID.
/// </summary>
internal readonly record struct ProtectionRuleWriteContext(
    string Library,
    string Operation,
    string Kind,
    string ExternalId,
    Guid RuleId);
