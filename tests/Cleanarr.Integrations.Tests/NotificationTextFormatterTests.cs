using Cleanarr.Domain.Automation;
using static Cleanarr.Integrations.Tests.NotificationTestValues;

namespace Cleanarr.Integrations.Tests;

/// <summary>Design 10 section 7.4: the shared plain-text message.</summary>
public sealed class NotificationTextFormatterTests
{
    [Fact]
    public void ARunMessageNamesTheEventFirstAndThePageLast()
    {
        var lines = NotificationTextFormatter.Format(Message()).Split('\n');

        Assert.Equal("Cleanarr automation deleted media", lines[0]);
        Assert.Equal("Movies execute run: completed (the free-space target was reached)", lines[1]);
        Assert.Equal("3 planned, 2 deleted, 1 refused", lines[2]);
        Assert.Equal("Expected to free 12.3 GB, free space at start 100 GB, free space at end 112 GB, target 110 GB",
            lines[3]);
        Assert.Equal("Open Automation in Cleanarr", lines[^1]);
    }

    [Fact]
    public void ALatchedRunOpensWithTheAcknowledgeLine()
    {
        var lines = NotificationTextFormatter.Format(Message(NotificationKind.RunNeedsAttention, true)).Split('\n');

        Assert.Equal(NotificationText.LatchedLine, lines[0]);
        Assert.Equal("Cleanarr automation needs attention", lines[1]);
        Assert.Contains("(a delete request failed)", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public void ALinkReplacesThePageName()
    {
        var message = Message() with { Link = new("https://cleanarr.home.example/automation/runs/1") };

        Assert.EndsWith("\nhttps://cleanarr.home.example/automation/runs/1", NotificationTextFormatter.Format(message),
            StringComparison.Ordinal);
    }

    [Fact]
    public void ATestNotificationIsOneFixedLine() =>
        Assert.Equal(NotificationText.TestLine,
            NotificationTextFormatter.Format(new()
            {
                SendId = Guid.NewGuid(),
                Kind = NotificationKind.Test,
                SentUtc = DateTimeOffset.UnixEpoch,
            }));

    [Fact]
    public void UnresolvedAttemptsNameTheDeletionsPage()
    {
        var text = NotificationTextFormatter.Format(new()
        {
            SendId = Guid.NewGuid(),
            Kind = NotificationKind.AttemptsNeedReview,
            SentUtc = DateTimeOffset.UnixEpoch,
            Unresolved =
            [
                new()
                {
                    Library = NotificationLibrary.Television,
                    Pending = 1,
                    Incomplete = 2,
                    FailedAfterSending = 3,
                    OldestAge = TimeSpan.FromHours(26),
                },
            ],
        });

        Assert.Equal(
            "Cleanarr deletion attempts need review\nTV: 1 pending, 2 incomplete, 3 failed after sending; oldest 1 d 2 h old\nOpen Deletions in Cleanarr",
            text);
    }

    [Fact]
    public void ADigestCountsItsEvents()
    {
        var text = NotificationTextFormatter.Format(new()
        {
            SendId = Guid.NewGuid(),
            Kind = NotificationKind.Digest,
            SentUtc = DateTimeOffset.UnixEpoch,
            Digest =
            [
                new() { Kind = NotificationKind.RunDeleted, Count = 3, EarliestUtc = new(2026, 12, 6, 14, 0, 0, TimeSpan.Zero) },
                new() { Kind = NotificationKind.AutomationPaused, Count = 1, EarliestUtc = new(2026, 12, 6, 15, 0, 0, TimeSpan.Zero) },
            ],
        });

        Assert.StartsWith("4 more automation events since 14:00 UTC\n3 runs that deleted media since 2026-12-06 14:00 UTC\n",
            text, StringComparison.Ordinal);
    }

    [Fact]
    public void TitlesAreCappedAtTenAndCutToOneHundredCharactersOnOneLine()
    {
        var titles = Enumerable.Range(1, 12).Select(index => $"Title {index}").ToList();
        titles[0] = new string('x', 150);
        titles[1] = "Line one\r\nLine two";

        var text = NotificationTextFormatter.Format(Message() with
        {
            Runs = [Message().Runs![0] with { Titles = titles }],
        });

        var lines = text.Split('\n');

        Assert.Contains("- " + new string('x', 100), lines);
        Assert.Contains("- Line one  Line two", lines);
        Assert.Contains("- Title 10", lines);
        Assert.DoesNotContain("- Title 11", lines);
        Assert.Contains("and 2 more", lines);
    }

    [Fact]
    public void ATitleCutNeverSplitsASurrogatePair()
    {
        var title = new string('a', 99) + "\U0001F3AC" + "tail";

        var text = NotificationTextFormatter.Format(Message() with
        {
            Runs = [Message().Runs![0] with { Titles = [title] }],
        });

        var line = text.Split('\n').Single(line => line.StartsWith("- a", StringComparison.Ordinal));
        Assert.Equal("- " + new string('a', 99), line);
    }

    [Fact]
    public void AnOverlongMessageDropsWholeLinesKeepingTheFirstLineAndTheLink()
    {
        var link = new Uri("https://cleanarr.home.example/automation");

        var runs = Enumerable
            .Range(0, 40)
            .Select(index => Message().Runs![0] with
            {
                RunId = Guid.NewGuid(),
                Titles = Enumerable.Range(0, 10).Select(title => $"{index}-{title}-" + new string('t', 90)).ToList(),
            })
            .ToList();

        var text = NotificationTextFormatter.Format(Message() with { Runs = runs, Link = link });
        var lines = text.Split('\n');

        Assert.True(text.Length <= NotificationTextFormatter.MaximumLength);
        Assert.Equal("Cleanarr automation deleted media", lines[0]);
        Assert.Equal(link.AbsoluteUri, lines[^1]);
        Assert.Matches(@"^and \d+ more lines$", lines[^2]);

        // Every kept body line is whole.
        var all = NotificationTextFormatter.Format(Message() with { Runs = runs, Link = null }).Split('\n');
        Assert.All(lines[1..^2], line => Assert.Contains(line, all));
    }

    [Fact]
    public void TheCutNeverEndsOnAHighSurrogate()
    {
        var text = new string('a', 9) + "\U0001F3AC";

        Assert.Equal(new string('a', 9), NotificationTextFormatter.Cut(text, 10));
        Assert.Equal(text, NotificationTextFormatter.Cut(text, 11));
    }

    [Fact]
    public void EveryStopReasonHasFixedText()
    {
        foreach (var reason in Enum.GetValues<AutomationStopReason>())
            Assert.NotEqual("a stop rule ended the run", NotificationText.StopReason(reason));
    }

    [Fact]
    public void TheMirroredRunStatusMatchesTheApplicationNames() =>
        Assert.Equal(["Running", "Completed", "Stopped", "Skipped", "Failed", "Interrupted"],
            Enum.GetNames<NotificationRunStatus>());
}

/// <summary>Design 10 section 6.4: headers and the Telegram body read share one timeout.</summary>
public sealed class NotificationTimeoutTests
{
    [Theory]
    [InlineData(20, 19, 1000)]
    [InlineData(20, 5, 15000)]
    [InlineData(10, 10, 100)]
    [InlineData(10, 12, 100)]
    public void TheBodyReadGetsOnlyWhatIsLeftOfTheTimeout(int timeoutSeconds, int elapsedSeconds, int expectedMilliseconds) =>
        Assert.Equal(TimeSpan.FromMilliseconds(expectedMilliseconds),
            NotificationHttp.Remaining(TimeSpan.FromSeconds(timeoutSeconds), TimeSpan.FromSeconds(elapsedSeconds)));
}

/// <summary>Review fixes: the link is never cut, and the webhook body carries only bounded titles.</summary>
public sealed class NotificationBoundsTests
{
    [Fact]
    public void ALinkTooLongToFitIsReplacedByThePageNameNotCut()
    {
        var link = new Uri("https://cleanarr.home.example/" + new string('p', 3600) + "/automation/runs/1");
        var text = NotificationTextFormatter.Format(NotificationTestValues.Message() with { Link = link });

        Assert.True(text.Length <= NotificationTextFormatter.MaximumLength);
        Assert.DoesNotContain("https://", text, StringComparison.Ordinal);
        Assert.EndsWith("\nOpen Automation in Cleanarr", text, StringComparison.Ordinal);
    }

    [Fact]
    public void TheWebhookBodyCarriesAtMostTenTitlesEachCutToOneHundredUnits()
    {
        var titles = Enumerable.Range(0, 12).Select(index => $"{index}-" + new string('t', 150)).ToList();
        titles[0] = new string('a', 99) + "\U0001F3AC";

        var message = NotificationTestValues.Message() with
        {
            Runs = [NotificationTestValues.Message().Runs![0] with { Titles = titles }],
        };

        var body = System.Text.Json.Nodes.JsonNode.Parse(WebhookNotificationClient.CreateBody(message))!;
        var sent = body["runs"]![0]!["titles"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();

        Assert.Equal(10, sent.Count);
        Assert.All(sent, title => Assert.True(title.Length <= NotificationTextFormatter.MaximumTitleLength));
        Assert.Equal(new string('a', 99), sent[0]);
        Assert.DoesNotContain(sent, title => title.StartsWith("10-", StringComparison.Ordinal));
        Assert.Contains("and 2 more", body["text"]!.GetValue<string>(), StringComparison.Ordinal);
    }
}
