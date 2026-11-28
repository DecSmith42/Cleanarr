using Cleanarr.E2E.Tests.Infrastructure;

namespace Cleanarr.E2E.Tests.Tests;

public sealed class ArtifactWriterTests
{
    [Theory]
    [InlineData("HostileReturnUrl_EndsAtHome_login?returnUrl=--evil.example_desktop",
        "HostileReturnUrl_EndsAtHome_login-returnUrl=--evil.example_desktop")]
    [InlineData("a:b*c\"d<e>f|g\\h/i", "a-b-c-d-e-f-g-h-i")]
    [InlineData("tab\there\nnewline", "tab-here-newline")]
    public void Sanitize_ReplacesCharactersInvalidOnAnyPlatformOrInArtifactPaths(string value, string expected) =>
        Assert.Equal(expected, ArtifactWriter.Sanitize(value));
}
