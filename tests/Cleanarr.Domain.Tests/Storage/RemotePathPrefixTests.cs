using Cleanarr.Domain.Storage;

namespace Cleanarr.Domain.Tests.Storage;

public sealed class RemotePathPrefixTests
{
    private static RemotePathPrefix Prefix(string value)
    {
        Assert.True(RemotePathPrefix.TryParse(value, out var prefix));

        return prefix!;
    }

    [Theory]
    [InlineData("/remote/movies")]
    [InlineData("/remote/movies/")]
    [InlineData("/remote/movies/Sample Film (2020)")]
    [InlineData("/remote//movies///Sample Film (2020)/")]
    public void Posix_MatchesItselfAndPathsBeneath(string itemPath) =>
        Assert.True(Prefix("/remote/movies").Contains(itemPath));

    [Theory]
    [InlineData("/remote/movies2")]
    [InlineData("/remote/movies2/Sample Film")]
    [InlineData("/remote/movie")]
    [InlineData("/remote")]
    [InlineData("/other/movies")]
    public void Posix_MatchesWholeSegmentsOnly(string itemPath) =>
        Assert.False(Prefix("/remote/movies").Contains(itemPath));

    [Theory]
    [InlineData("/remote/movies/")]
    [InlineData("//remote//movies//")]
    public void Posix_TrailingAndDoubledSeparatorsInThePrefixAreIgnored(string prefix)
    {
        Assert.True(Prefix(prefix).Contains("/remote/movies/Sample Film"));
        Assert.Equal(Prefix("/remote/movies").Canonical, Prefix(prefix).Canonical);
        Assert.Equal(2, Prefix(prefix).SegmentCount);
    }

    [Fact]
    public void Posix_IsCaseSensitive()
    {
        Assert.False(Prefix("/remote/movies").Contains("/Remote/Movies/Sample Film"));
        Assert.NotEqual(Prefix("/remote/movies").Canonical, Prefix("/Remote/Movies").Canonical);
    }

    [Fact]
    public void Posix_BackslashIsAnOrdinaryCharacter() =>
        Assert.False(Prefix("/remote/movies").Contains(@"/remote\movies/Sample Film"));

    [Fact]
    public void Posix_RootAloneMatchesEveryPosixPath()
    {
        var root = Prefix("/");

        Assert.Equal(0, root.SegmentCount);
        Assert.True(root.Contains("/"));
        Assert.True(root.Contains("/anything/at/all"));
        Assert.False(root.Contains(@"D:\Media"));
        Assert.False(root.Contains(@"\\nas.example\media"));
    }

    [Theory]
    [InlineData(@"D:\Media\Movies\Sample Film")]
    [InlineData(@"d:\media\movies\sample film")]
    [InlineData(@"D:/Media/Movies/Sample Film")]
    [InlineData(@"D:\Media/Movies\\Sample Film\")]
    [InlineData(@"D:\MEDIA\MOVIES")]
    public void Windows_IsCaseInsensitiveWithEitherSeparator(string itemPath) =>
        Assert.True(Prefix(@"D:\Media\Movies").Contains(itemPath));

    [Theory]
    [InlineData(@"D:\Media\Movies2")]
    [InlineData(@"D:\Media")]
    [InlineData(@"E:\Media\Movies")]
    public void Windows_MatchesWholeSegmentsOnTheSameDrive(string itemPath) =>
        Assert.False(Prefix(@"D:\Media\Movies").Contains(itemPath));

    [Theory]
    [InlineData(@"D:/Media/Movies/")]
    [InlineData(@"d:\media\movies")]
    [InlineData(@"D:\\Media\\Movies\\")]
    public void Windows_SpellingsOfOnePathShareACanonicalForm(string spelling) =>
        Assert.Equal(Prefix(@"D:\Media\Movies").Canonical, Prefix(spelling).Canonical);

    [Fact]
    public void Windows_DriveRootMatchesTheWholeDrive()
    {
        var root = Prefix(@"D:\");

        Assert.Equal(1, root.SegmentCount);
        Assert.True(root.Contains(@"D:\Media"));
        Assert.False(root.Contains(@"E:\Media"));
    }

    [Theory]
    [InlineData(@"\\nas.example\media\tv\Sample Show")]
    [InlineData(@"\\NAS.EXAMPLE\MEDIA")]
    [InlineData(@"\\nas.example/media/tv")]
    public void Unc_MatchesTheShareAndBeneath(string itemPath) =>
        Assert.True(Prefix(@"\\nas.example\media").Contains(itemPath));

    [Theory]
    [InlineData(@"\\nas.example\media2")]
    [InlineData(@"\\nas.example\media2\tv")]
    [InlineData(@"\\other.example\media")]
    [InlineData(@"D:\nas.example\media")]
    [InlineData("/nas.example/media")]
    public void Unc_MatchesWholeSegmentsOnTheSameServer(string itemPath) =>
        Assert.False(Prefix(@"\\nas.example\media").Contains(itemPath));

    [Fact]
    public void DriveLetterAndPosixNeverMatchEachOther()
    {
        Assert.False(Prefix(@"D:\Media").Contains("/Media"));
        Assert.False(Prefix("/media").Contains(@"D:\media"));
        Assert.Equal(StoragePathStyle.Windows, Prefix(@"D:\Media").Style);
        Assert.Equal(StoragePathStyle.Windows, Prefix(@"\\nas.example\media").Style);
        Assert.Equal(StoragePathStyle.Posix, Prefix("/media").Style);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("remote/movies")]
    [InlineData("./remote")]
    [InlineData("D:")]
    [InlineData("D:Media")]
    [InlineData(@"\\")]
    [InlineData(@"\Media")]
    [InlineData("/remote/./movies")]
    [InlineData("/remote/../movies")]
    [InlineData("/remote/movies/..")]
    [InlineData(@"D:\Media\..\Movies")]
    [InlineData(@"\\nas.example\.\media")]
    [InlineData("/remote/mo\0vies")]
    [InlineData("/remote/mo\tvies")]
    [InlineData("/remote/movies\n")]
    [InlineData("/remote/mo\u007Fvies")]
    [InlineData(" /remote/movies")]
    public void InvalidPaths_AreRefusedAndNeverContained(string? value)
    {
        Assert.False(RemotePathPrefix.TryParse(value, out var prefix));
        Assert.Null(prefix);
        Assert.False(Prefix("/").Contains(value));
        Assert.False(Prefix(@"D:\").Contains(value));
    }

    [Fact]
    public void ToString_DoesNotContainThePath() =>
        Assert.DoesNotContain("secret", Prefix("/remote/secret").ToString(), StringComparison.OrdinalIgnoreCase);
}
