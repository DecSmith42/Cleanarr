namespace Cleanarr.E2EHost.Fakes;

/// <summary>How <see cref="FakeSeerrClient" /> answers a media record DELETE.</summary>
public enum FakeSeerrMediaDeleteFault
{
    /// <summary>204, as Seerr answers whether or not the record exists.</summary>
    None,

    /// <summary>An HTTP 500 error status.</summary>
    Fail,

    /// <summary>An HTTP 403 error status, as Seerr answers a key without <c>MANAGE_REQUESTS</c>.</summary>
    Forbidden,

    /// <summary>No answer: a timeout, with Seerr's outcome unknown.</summary>
    TimeOut,
}
