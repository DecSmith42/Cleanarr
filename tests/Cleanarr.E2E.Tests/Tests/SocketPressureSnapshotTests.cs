using System.Text.RegularExpressions;
using Cleanarr.E2E.Tests.Infrastructure;

namespace Cleanarr.E2E.Tests.Tests;

public sealed class SocketPressureSnapshotTests
{
    [Fact]
    public void Capture_ReportsEveryPart_AndOnlyCounts()
    {
        var snapshot = SocketPressureSnapshot.Capture();

        Assert.StartsWith("Socket pressure snapshot:", snapshot);

        foreach (var label in new[] { " tcp: ", " dynamic ports: ", " memory: ", " chromium: " })
            Assert.Contains(label, snapshot);

        Assert.DoesNotContain(Environment.MachineName, snapshot, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.UserName, snapshot, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(new Regex(@"\d+\.\d+\.\d+\.\d+"), snapshot);
        Assert.DoesNotContain("::", snapshot);
    }
}
