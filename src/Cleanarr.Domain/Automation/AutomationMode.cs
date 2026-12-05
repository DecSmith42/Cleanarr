namespace Cleanarr.Domain.Automation;

/// <summary>What a library's automation policy lets a scheduled automation run do.</summary>
public enum AutomationMode
{
    /// <summary>No automation runs for the library. The default.</summary>
    Off,

    /// <summary>Runs record what would be deleted and send nothing.</summary>
    DryRun,

    /// <summary>
    ///     Scheduled runs send DELETE requests within the policy's limits. It takes effect only while the host's master
    ///     switch, <c>Automation:AllowExecution</c>, is on; a manual run is always a dry-run.
    /// </summary>
    Execute,
}
