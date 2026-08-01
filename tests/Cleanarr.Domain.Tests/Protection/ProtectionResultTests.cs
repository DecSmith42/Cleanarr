using Cleanarr.Domain.Protection;

namespace Cleanarr.Domain.Tests.Protection;

public sealed class ProtectionResultTests
{
    [Fact]
    public void NotProtected_HasNoFindings()
    {
        var result = ProtectionResult.NotProtected();

        Assert.False(result.IsProtected);
        Assert.Empty(result.Findings);
    }

    [Fact]
    public void Protect_WithFindings_IsProtected()
    {
        var finding = new ProtectionFinding
        {
            Reason = ProtectionReason.AllowlistedMovie,
            Explanation = "TMDb ID is on the movie allowlist.",
        };

        var result = ProtectionResult.Protect(finding);

        Assert.True(result.IsProtected);
        Assert.Single(result.Findings);
        Assert.Equal(ProtectionReason.AllowlistedMovie, result.Findings[0].Reason);
    }

    [Fact]
    public void Protect_WithNoFindings_Throws() =>
        Assert.Throws<ArgumentException>(() => ProtectionResult.Protect());
}
