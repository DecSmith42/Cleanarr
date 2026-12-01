namespace Cleanarr.Domain.Automation;

/// <summary>What a library's automation policy lets a scheduled automation run do.</summary>
public enum AutomationMode
{
    /// <summary>No automation runs for the library. The default.</summary>
    Off,

    /// <summary>Runs record what would be deleted and send nothing.</summary>
    DryRun,

    /// <summary>
    ///     Runs send DELETE requests within the policy's limits. No version of Cleanarr accepts it yet: policy
    ///     validation refuses to save it until execution is implemented.
    /// </summary>
    Execute,
}
