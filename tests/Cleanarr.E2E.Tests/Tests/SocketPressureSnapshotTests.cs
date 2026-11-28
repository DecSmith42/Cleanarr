using System.Text.RegularExpressions;
using Cleanarr.E2E.Tests.Infrastructure;

namespace Cleanarr.E2E.Tests.Tests;

public sealed partial class SocketPressureSnapshotTests
{
    // Every value the snapshot may hold: counts, a few fixed words, and an exception type name when a part cannot be
    // read. Anything else, such as an address, a port list or a machine or user name, fails the match.
    private const string Unavailable = @"unavailable \((?:[A-Za-z][A-Za-z0-9]*|error \d+)\)";

    private const string Tcp = $@"tcp: (?:(?:[A-Za-z][A-Za-z0-9]*=\d+ )*Listen=\d+|{Unavailable})";
    private const string Ports = $@"dynamic ports: (?:start=\d+ count=\d+|n/a|timed out|unparsed|{Unavailable})";

    private const string Memory =
        $@"memory: (?:load=\d+% physical free=\d+MiB/\d+MiB commit free=\d+MiB/\d+MiB|process GC heap=\d+MiB|{Unavailable})";

    private const string Chromium =
        $@"chromium: (?:processes=\d+ handles=\d+ test process handles=\d+|{Unavailable})";

    [Fact]
    public void Capture_MatchesTheCountsOnlyFormat()
    {
        var snapshot = SocketPressureSnapshot.Capture();

        Assert.Matches(SnapshotFormat(), snapshot);
    }

    [Theory]
    [InlineData("Established=3 Listen=2", true)]
    [InlineData("Listen=2", true)]
    [InlineData("TimeWait=9 FinWait1=1 FinWait2=4 Listen=2", true)]
    [InlineData(" Listen=2", false)]
    [InlineData("Established=3 Listen=2 127.0.0.1", false)]
    [InlineData("host-name Listen=2", false)]
    [InlineData("Established=3 Listen=2 runner", false)]
    public void SnapshotFormat_RejectsAnythingButCounts(string tcp, bool expected)
    {
        var snapshot = $"Socket pressure snapshot: tcp: {tcp}; dynamic ports: n/a; " +
                       "memory: process GC heap=5MiB; chromium: unavailable (Win32Exception);";

        Assert.Equal(expected, SnapshotFormat().IsMatch(snapshot));
    }

    [GeneratedRegex($"^Socket pressure snapshot: {Tcp}; {Ports}; {Memory}; {Chromium};$")]
    private static partial Regex SnapshotFormat();
}
